using System.Text;

namespace Margin.Api.Tests;

internal static class PdfFixtureBuilder
{
    public static MemoryStream Create(params string[] pageTexts)
    {
        var objects = new List<string>();
        var pageIds = new List<int>();
        var nextId = 3;
        foreach (var text in pageTexts)
        {
            pageIds.Add(nextId);
            var contentId = nextId + 1;
            var escaped = text.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
            var content = $"BT /F1 12 Tf 72 720 Td ({escaped}) Tj ET";
            objects.Add($"{nextId} 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 0 0 R >> >> /Contents {contentId} 0 R >>\nendobj\n");
            objects.Add($"{contentId} 0 obj\n<< /Length {Encoding.ASCII.GetByteCount(content)} >>\nstream\n{content}\nendstream\nendobj\n");
            nextId += 2;
        }
        var fontId = nextId;
        for (var i = 0; i < objects.Count; i += 2) objects[i] = objects[i].Replace("/F1 0 0 R", $"/F1 {fontId} 0 R");

        var all = new List<string>
        {
            "1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n",
            $"2 0 obj\n<< /Type /Pages /Kids [{string.Join(' ', pageIds.Select(id => $"{id} 0 R"))}] /Count {pageIds.Count} >>\nendobj\n"
        };
        all.AddRange(objects);
        all.Add($"{fontId} 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>\nendobj\n");

        using var output = new MemoryStream();
        void Write(string value) { var bytes = Encoding.ASCII.GetBytes(value); output.Write(bytes); }
        Write("%PDF-1.4\n");
        var offsets = new List<long> { 0 };
        foreach (var obj in all) { offsets.Add(output.Position); Write(obj); }
        var xref = output.Position;
        Write($"xref\n0 {all.Count + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) Write($"{offset:0000000000} 00000 n \n");
        Write($"trailer\n<< /Size {all.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");
        return new MemoryStream(output.ToArray());
    }
}

