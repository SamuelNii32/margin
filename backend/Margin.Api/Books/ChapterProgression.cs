using System.Text.RegularExpressions;
using Margin.Api.Domain;

namespace Margin.Api.Books;

public static partial class ChapterProgression
{
    public static bool RequiresReview(Chapter chapter)
        => chapter.Kind == ReadingSectionKind.Chapter
            && !chapter.IsFrontMatter
            && !IntroductoryTitle().IsMatch(chapter.Title.Trim());

    [GeneratedRegex(@"^(?:introduction|introductory note|preface|foreword|prologue)\b", RegexOptions.IgnoreCase)]
    private static partial Regex IntroductoryTitle();
}
