namespace PrescriptionManagement.Domain;

public static class Identifier
{
    public static bool IsValid(string? value) =>
        value is { Length: >= 1 and <= 64 } && char.IsAsciiLetterOrDigit(value[0]) &&
        value.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-');
}
