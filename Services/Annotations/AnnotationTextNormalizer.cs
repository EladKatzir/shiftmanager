namespace ShiftManager.Services.Annotations;

public static class AnnotationTextNormalizer
{
    public const int FreeTextMaxLength = 1000;
    public const int CellNoteMaxLength = 2000;
    public const int PreviewMaxLength = 200;

    public static string Normalize(string? text) => throw new NotImplementedException();

    public static (string Preview, bool HasMore) BuildPreview(string normalized) => throw new NotImplementedException();
}
