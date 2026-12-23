using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;
#if NET8_0_OR_GREATER
using System.Text.Json;
#else
using System.Web.Script.Serialization;
#endif

namespace CadDetailLibrary.Compat;

internal static class NetCompat
{
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

    private const int EM_SETCUEBANNER = 0x1501;

    internal static int Clamp(int value, int min, int max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    internal static double Clamp(double value, double min, double max)
    {
        if (value < min) return min;
        if (value > max) return max;
        return value;
    }

    internal static bool ContainsIgnoreCase(string source, string value) =>
        source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;

    internal static string GetRelativePath(string relativeTo, string path)
    {
#if NET8_0_OR_GREATER
        return Path.GetRelativePath(relativeTo, path);
#else
        string baseFull = Path.GetFullPath(relativeTo).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string targetFull = Path.GetFullPath(path);
        if (string.Equals(baseFull.TrimEnd(Path.DirectorySeparatorChar), targetFull.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
        {
            return ".";
        }

        var baseUri = new Uri(baseFull);
        var targetUri = new Uri(targetFull);
        string rel = Uri.UnescapeDataString(baseUri.MakeRelativeUri(targetUri).ToString());
        return rel.Replace('/', Path.DirectorySeparatorChar);
#endif
    }

    internal static string ComputeShortSha256Hex(string input)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(input));
        var sb = new StringBuilder(24);
        for (int i = 0; i < 12; i++)
        {
            sb.Append(hash[i].ToString("X2"));
        }
        return sb.ToString();
    }

    internal static void SetPlaceholder(TextBox box, string placeholder)
    {
#if NET8_0_OR_GREATER
        box.PlaceholderText = placeholder;
#else
        void Apply()
        {
            if (box.IsHandleCreated)
            {
                SendMessage(box.Handle, EM_SETCUEBANNER, (IntPtr)1, placeholder);
            }
        }
        if (box.IsHandleCreated)
        {
            Apply();
        }
        else
        {
            box.HandleCreated += (_, _) => Apply();
        }
#endif
    }

    internal static void SetFolderDialogTitle(FolderBrowserDialog dialog, string description)
    {
        dialog.Description = description;
#if NET8_0_OR_GREATER
        dialog.UseDescriptionForTitle = true;
#endif
    }
}

internal static class JsonCompat
{
#if NET8_0_OR_GREATER
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    internal static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    internal static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Options);
#else
    private static JavaScriptSerializer CreateSerializer() => new() { MaxJsonLength = int.MaxValue };

    internal static string Serialize<T>(T value) => CreateSerializer().Serialize(value);

    internal static T? Deserialize<T>(string json) => CreateSerializer().Deserialize<T>(json);
#endif
}
