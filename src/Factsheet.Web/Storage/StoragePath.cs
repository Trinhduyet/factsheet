namespace Factsheet.Web.Storage;

internal static class StoragePath
{
    public static bool IsSafeSegment(string segment)
    {
        if (segment is "" or "." or ".."
            || segment.Any(character => character is '/' or '\\' or ':' || char.IsControl(character)))
        {
            return false;
        }

        if (!OperatingSystem.IsWindows()) return true;
        if (segment.EndsWith('.') || segment.EndsWith(' ') || segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return false;
        }

        var extensionStart = segment.IndexOf('.');
        var name = (extensionStart < 0 ? segment : segment[..extensionStart]).TrimEnd(' ').ToUpperInvariant();
        if (name is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$") return false;
        return name.Length != 4 || name[3] is not (>= '1' and <= '9' or '¹' or '²' or '³')
            || (!name.StartsWith("COM", StringComparison.Ordinal) && !name.StartsWith("LPT", StringComparison.Ordinal));
    }
}
