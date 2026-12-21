using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Margin.Api.Configuration;
using Margin.Api.Data;
using Margin.Api.Domain;
using Margin.Api.Identity;
using Margin.Api.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Margin.Api.Tests;

[Collection("PDF range streaming")]
public sealed class PdfRangeStreamingTests
{
    private const long PdfLength = 50L * 1024 * 1024;
    private readonly ITestOutputHelper output;

    public PdfRangeStreamingTests(ITestOutputHelper output) => this.output = output;

    [Fact]
    public async Task Full_and_single_range_requests_forward_exact_bytes_and_headers()
    {
        const long fixtureLength = 256 * 1024;
        using var upstream = new ControlledPdfUpstream(fixtureLength);
        using var factory = new PdfProxyFactory(upstream.Client);
        var fixture = await factory.SeedAsync("books/range.pdf", fixtureLength);
        using var client = factory.ClientFor(fixture.OwnerId);

        using (var full = await client.GetAsync($"/api/books/{fixture.BookId}/pdf", TestContext.Current.CancellationToken))
        {
            Assert.Equal(HttpStatusCode.OK, full.StatusCode);
            Assert.Equal("application/pdf", full.Content.Headers.ContentType?.MediaType);
            Assert.Equal(fixtureLength, full.Content.Headers.ContentLength);
            Assert.Contains("bytes", full.Headers.AcceptRanges);
            Assert.Equal(fixtureLength, (await full.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken)).LongLength);
        }

        await AssertRangeAsync(client, fixture.BookId, new RangeHeaderValue(17, 44), 17, 44, fixtureLength);
        await AssertRangeAsync(client, fixture.BookId, new RangeHeaderValue(1_000, null), 1_000, fixtureLength - 1, fixtureLength);
        await AssertRangeAsync(client, fixture.BookId, new RangeHeaderValue(null, 31), fixtureLength - 31, fixtureLength - 1, fixtureLength);
        await AssertRangeAsync(client, fixture.BookId, new RangeHeaderValue(fixtureLength - 1, fixtureLength - 1), fixtureLength - 1, fixtureLength - 1, fixtureLength);

        Assert.True(upstream.SawPrivateCredentials);
        Assert.Equal(5, upstream.RequestCount);
    }

    [Fact]
    public async Task Invalid_multiple_and_unsatisfiable_ranges_are_handled_without_false_partial_responses()
    {
        using var upstream = new ControlledPdfUpstream(PdfLength);
        using var factory = new PdfProxyFactory(upstream.Client);
        var fixture = await factory.SeedAsync("books/range.pdf", PdfLength);
        using var client = factory.ClientFor(fixture.OwnerId);

        using (var malformed = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.BookId}/pdf"))
        {
            malformed.Headers.TryAddWithoutValidation("Range", "items=0-10");
            using var response = await client.SendAsync(malformed, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        using (var multiple = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.BookId}/pdf"))
        {
            multiple.Headers.TryAddWithoutValidation("Range", "bytes=0-1,4-5");
            using var response = await client.SendAsync(multiple, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        Assert.Equal(0, upstream.RequestCount);

        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.BookId}/pdf");
        request.Headers.Range = new RangeHeaderValue(PdfLength, PdfLength + 10);
        using var unsatisfiable = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, unsatisfiable.StatusCode);
        Assert.Equal($"bytes */{PdfLength}", unsatisfiable.Content.Headers.ContentRange?.ToString());
        Assert.Empty(await unsatisfiable.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, upstream.RequestCount);
    }

    [Fact]
    public async Task Ownership_is_resolved_before_private_storage_is_called()
    {
        using var upstream = new ControlledPdfUpstream(PdfLength);
        using var factory = new PdfProxyFactory(upstream.Client);
        var fixture = await factory.SeedAsync("books/private.pdf", PdfLength);
        using var otherAccount = factory.ClientFor(Guid.NewGuid());

        using var response = await otherAccount.GetAsync($"/api/books/{fixture.BookId}/pdf", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, upstream.RequestCount);
    }

    [Theory]
    [InlineData("upstream-failure.pdf", HttpStatusCode.ServiceUnavailable)]
    [InlineData("ignored-range.pdf", HttpStatusCode.BadGateway)]
    [InlineData("malformed-range.pdf", HttpStatusCode.BadGateway)]
    public async Task Upstream_failures_and_invalid_partial_contracts_fail_safely(string storageKey, HttpStatusCode expected)
    {
        using var upstream = new ControlledPdfUpstream(PdfLength);
        using var factory = new PdfProxyFactory(upstream.Client);
        var fixture = await factory.SeedAsync(storageKey, PdfLength);
        using var client = factory.ClientFor(fixture.OwnerId);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.BookId}/pdf");
        request.Headers.Range = new RangeHeaderValue(0, 19);

        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(expected, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("upstream-secret-body", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Storage_returns_headers_before_reading_and_disposal_closes_the_upstream_stream()
    {
        var stream = new TrackingReadStream(Enumerable.Range(0, 32).Select(x => (byte)x).ToArray());
        using var http = new HttpClient(new TrackingResponseHandler(stream)) { BaseAddress = new Uri("https://storage.invalid") };
        var storage = new SupabaseDocumentStorage(http, Options.Create(new SupabaseStorageOptions
        {
            Url = "https://storage.invalid",
            Bucket = "private-pdfs",
            ServiceRoleKey = "fixture-service-role"
        }));

        var source = await storage.OpenReadResponseAsync("owner/book.pdf", new RangeHeaderValue(0, 31), TestContext.Current.CancellationToken);

        Assert.Equal(0, stream.BytesRead);
        Assert.False(stream.IsDisposed);
        await source.DisposeAsync();
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task Downstream_cancellation_stops_copying_and_disposes_the_upstream_stream()
    {
        var stream = new CancellationTrackingStream();
        var source = new DocumentReadResponse(206, stream, 1, "bytes 0-0/1", null, null, true);
        using var aborted = new CancellationTokenSource();
        var context = new DefaultHttpContext();
        context.Response.Body = Stream.Null;
        context.RequestAborted = aborted.Token;
        var execution = new Margin.Api.Books.PrivatePdfResult(source).ExecuteAsync(context);
        await stream.Started.Task.WaitAsync(TestContext.Current.CancellationToken);

        aborted.Cancel();
        await execution;

        Assert.True(stream.CancellationObserved);
        Assert.True(stream.IsDisposed);
    }

    [Fact]
    public async Task Upstream_timeout_is_sanitized_and_is_not_retried()
    {
        var handler = new TimeoutHandler();
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://storage.invalid") };
        var storage = new SupabaseDocumentStorage(http, Options.Create(new SupabaseStorageOptions
        {
            Url = "https://storage.invalid",
            Bucket = "private-pdfs",
            ServiceRoleKey = "fixture-service-role"
        }));

        var exception = await Assert.ThrowsAsync<DocumentStorageReadException>(() =>
            storage.OpenReadResponseAsync("owner/book.pdf", new RangeHeaderValue(0, 31), TestContext.Current.CancellationToken));

        Assert.True(exception.IsTransient);
        Assert.Equal(503, exception.UpstreamStatusCode);
        Assert.Equal(1, handler.CallCount);
    }

    [Fact]
    public async Task Four_concurrent_one_megabyte_ranges_stay_bounded_and_never_transfer_the_full_object()
    {
        using var upstream = new ControlledPdfUpstream(PdfLength, delayEachChunk: true);
        using var factory = new PdfProxyFactory(upstream.Client);
        var fixture = await factory.SeedAsync("books/large.pdf", PdfLength);
        using var client = factory.ClientFor(fixture.OwnerId);

        await AssertRangeAsync(client, fixture.BookId, new RangeHeaderValue(0, 0), 0, 0, PdfLength);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var process = Process.GetCurrentProcess();
        process.Refresh();
        var baseline = process.WorkingSet64;
        var peak = baseline;
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                process.Refresh();
                peak = Math.Max(peak, process.WorkingSet64);
                await Task.Delay(2, sampling.Token).ConfigureAwait(false);
            }
        }, CancellationToken.None);

        try
        {
            var tasks = Enumerable.Range(0, 4).Select(async index =>
            {
                var start = 2L * 1024 * 1024 + index * 1024L * 1024;
                using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{fixture.BookId}/pdf");
                request.Headers.Range = new RangeHeaderValue(start, start + 1024 * 1024 - 1);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, TestContext.Current.CancellationToken);
                Assert.Equal(HttpStatusCode.PartialContent, response.StatusCode);
                await using var body = await response.Content.ReadAsStreamAsync(TestContext.Current.CancellationToken);
                await body.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);
            });
            await Task.WhenAll(tasks);
        }
        finally
        {
            sampling.Cancel();
            try { await sampler; } catch (OperationCanceledException) { }
        }

        process.Refresh();
        peak = Math.Max(peak, process.WorkingSet64);
        var peakDelta = Math.Max(0, peak - baseline);
        output.WriteLine(
            $"PDF_RANGE_MEMORY baseline={baseline} peak={peak} delta={peakDelta} maxConcurrent={upstream.MaxConcurrent} bytes={upstream.BytesWritten}");
        Assert.True(peakDelta <= 32L * 1024 * 1024, $"Peak working-set delta was {peakDelta:N0} bytes.");
        Assert.True(upstream.MaxConcurrent >= 2);
        Assert.Equal(4L * 1024 * 1024 + 1, upstream.BytesWritten);
    }

    private static async Task AssertRangeAsync(HttpClient client, Guid bookId, RangeHeaderValue range, long expectedStart, long expectedEnd, long totalLength)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/books/{bookId}/pdf");
        request.Headers.Range = range;
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        if (response.StatusCode != HttpStatusCode.PartialContent)
            Assert.Fail($"Expected 206 for {range}, got {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        Assert.Equal($"bytes {expectedStart}-{expectedEnd}/{totalLength}", response.Content.Headers.ContentRange?.ToString());
        Assert.Equal(expectedEnd - expectedStart + 1, response.Content.Headers.ContentLength);
        var bytes = await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expectedEnd - expectedStart + 1, bytes.LongLength);
        for (var i = 0; i < bytes.Length; i++) Assert.Equal(ExpectedByte(expectedStart + i), bytes[i]);
    }

    private static byte ExpectedByte(long offset) => (byte)(offset % 251);

    [CollectionDefinition("PDF range streaming", DisableParallelization = true)]
    public sealed class PdfRangeStreamingCollection;

    private sealed class PdfProxyFactory(HttpClient upstreamClient) : WebApplicationFactory<Program>
    {
        private readonly string databaseName = $"margin-pdf-range-{Guid.NewGuid():N}";

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.ConfigureServices(services =>
            {
                services.RemoveAll<DbContextOptions<MarginDbContext>>();
                services.RemoveAll<DbContextOptions>();
                services.RemoveAll<IDbContextOptionsConfiguration<MarginDbContext>>();
                services.RemoveAll<MarginDbContext>();
                services.AddDbContext<MarginDbContext>(options => options.UseInMemoryDatabase(databaseName));
                services.RemoveAll<ICurrentUser>();
                services.AddScoped<ICurrentUser, HeaderCurrentUser>();
                services.RemoveAll<IDocumentStorage>();
                services.AddSingleton<IDocumentStorage>(new SupabaseDocumentStorage(upstreamClient, Options.Create(new SupabaseStorageOptions
                {
                    Url = "http://storage.test",
                    Bucket = "private-pdfs",
                    ServiceRoleKey = "fixture-service-role"
                })));
            });
        }

        public HttpClient ClientFor(Guid userId)
        {
            var client = CreateClient();
            client.DefaultRequestHeaders.Add("X-Margin-Test-User", userId.ToString());
            return client;
        }

        public async Task<PdfFixture> SeedAsync(string storageKey, long length)
        {
            _ = CreateClient();
            await using var scope = Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<MarginDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            var fixture = new PdfFixture(Guid.NewGuid(), Guid.NewGuid());
            db.Books.Add(new Book
            {
                Id = fixture.BookId,
                OwnerId = fixture.OwnerId,
                Title = "Range fixture",
                OriginalFileName = "range.pdf",
                StorageKey = storageKey,
                FileSizeBytes = length,
                PageCount = 1,
                ProcessingStatus = ProcessingStatus.Ready
            });
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            return fixture;
        }
    }

    private sealed class HeaderCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
    {
        public Guid UserId { get; } = Guid.TryParse(accessor.HttpContext?.Request.Headers["X-Margin-Test-User"].ToString(), out var id)
            ? id : throw new UnauthorizedAccessException();
    }

    private sealed record PdfFixture(Guid OwnerId, Guid BookId);

    private sealed class ControlledPdfUpstream : IDisposable
    {
        private readonly IHost host;
        private readonly long length;
        private readonly bool delayEachChunk;
        private int requestCount;
        private int active;
        private int maxConcurrent;
        private long bytesWritten;
        private int sawPrivateCredentials;

        public ControlledPdfUpstream(long length, bool delayEachChunk = false)
        {
            this.length = length;
            this.delayEachChunk = delayEachChunk;
            host = Host.CreateDefaultBuilder()
                .ConfigureWebHost(builder => builder.UseTestServer().Configure(app => app.Run(ServeAsync)))
                .Start();
            Client = host.GetTestClient();
            Client.BaseAddress = new Uri("http://storage.test");
        }

        public HttpClient Client { get; }
        public int RequestCount => Volatile.Read(ref requestCount);
        public int MaxConcurrent => Volatile.Read(ref maxConcurrent);
        public long BytesWritten => Interlocked.Read(ref bytesWritten);
        public bool SawPrivateCredentials => Volatile.Read(ref sawPrivateCredentials) == 1;

        private async Task ServeAsync(HttpContext context)
        {
            Interlocked.Increment(ref requestCount);
            var concurrent = Interlocked.Increment(ref active);
            while (true)
            {
                var prior = Volatile.Read(ref maxConcurrent);
                if (concurrent <= prior || Interlocked.CompareExchange(ref maxConcurrent, concurrent, prior) == prior) break;
            }
            try
            {
                if (context.Request.Headers.Authorization == "Bearer fixture-service-role" && context.Request.Headers["apikey"] == "fixture-service-role")
                    Volatile.Write(ref sawPrivateCredentials, 1);
                var key = context.Request.Path.Value ?? "";
                if (key.EndsWith("upstream-failure.pdf", StringComparison.Ordinal))
                {
                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                    await context.Response.WriteAsync("upstream-secret-body", context.RequestAborted);
                    return;
                }

                var range = context.Request.GetTypedHeaders().Range;
                if (key.EndsWith("ignored-range.pdf", StringComparison.Ordinal)) range = null;
                long start = 0, end = length - 1;
                if (range is not null)
                {
                    var item = range.Ranges.Single();
                    start = item.From ?? Math.Max(0, length - item.To!.Value);
                    end = item.From.HasValue ? Math.Min(item.To ?? length - 1, length - 1) : length - 1;
                    if (start >= length)
                    {
                        context.Response.StatusCode = StatusCodes.Status416RangeNotSatisfiable;
                        context.Response.Headers.ContentRange = $"bytes */{length}";
                        return;
                    }
                    context.Response.StatusCode = StatusCodes.Status206PartialContent;
                    context.Response.Headers.ContentRange = key.EndsWith("malformed-range.pdf", StringComparison.Ordinal)
                        ? $"bytes {start + 1}-{end}/{length}"
                        : $"bytes {start}-{end}/{length}";
                }
                else context.Response.StatusCode = StatusCodes.Status200OK;

                context.Response.ContentType = "application/pdf";
                context.Response.ContentLength = end - start + 1;
                context.Response.Headers.AcceptRanges = "bytes";
                var buffer = new byte[16 * 1024];
                for (var offset = start; offset <= end;)
                {
                    var count = (int)Math.Min(buffer.Length, end - offset + 1);
                    for (var i = 0; i < count; i++) buffer[i] = ExpectedByte(offset + i);
                    await context.Response.Body.WriteAsync(buffer.AsMemory(0, count), context.RequestAborted);
                    Interlocked.Add(ref bytesWritten, count);
                    offset += count;
                    if (delayEachChunk) await Task.Delay(1, context.RequestAborted);
                }
            }
            finally { Interlocked.Decrement(ref active); }
        }

        public void Dispose()
        {
            Client.Dispose();
            host.Dispose();
        }
    }

    private sealed class TrackingResponseHandler(TrackingReadStream stream) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(stream),
                RequestMessage = request
            };
            response.Content.Headers.ContentLength = 32;
            response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 31, 32);
            response.Headers.AcceptRanges.Add("bytes");
            return Task.FromResult(response);
        }
    }

    private sealed class TimeoutHandler : HttpMessageHandler
    {
        public int CallCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromException<HttpResponseMessage>(new TaskCanceledException("fixture timeout"));
        }
    }

    private sealed class TrackingReadStream(byte[] bytes) : MemoryStream(bytes, writable: false)
    {
        public long BytesRead { get; private set; }
        public bool IsDisposed { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var read = base.Read(buffer, offset, count);
            BytesRead += read;
            return read;
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var pending = base.ReadAsync(buffer, cancellationToken);
            if (pending.IsCompletedSuccessfully)
            {
                BytesRead += pending.Result;
                return pending;
            }
            return CountAsync(pending);
        }

        private async ValueTask<int> CountAsync(ValueTask<int> pending)
        {
            var read = await pending;
            BytesRead += read;
            return read;
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }

    private sealed class CancellationTrackingStream : Stream
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool CancellationObserved { get; private set; }
        public bool IsDisposed { get; private set; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return 0;
            }
            catch (OperationCanceledException)
            {
                CancellationObserved = true;
                throw;
            }
        }

        protected override void Dispose(bool disposing)
        {
            IsDisposed = true;
            base.Dispose(disposing);
        }
    }
}
