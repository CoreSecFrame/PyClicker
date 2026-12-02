using System.Text.Json;
using System.Xml.Linq;

namespace PyClickerRecorder;

internal static class DesktopFiles
{
    private static readonly string ApplicationData = FindApplicationData();
    private static readonly string DirectoryPath = Path.Combine(ApplicationData, "PyClickerRecorderFree");
    public static readonly string Macros = Path.Combine(DirectoryPath, "macros.json");
    public static readonly string Workflows = Path.Combine(DirectoryPath, "Workflows", "workflows.json");
    public static readonly string Preferences = Path.Combine(DirectoryPath, "preferences.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    public static T? Read<T>(string path) => File.Exists(path) ? Deserialize<T>(File.ReadAllText(path)) : default;
    public static T? Deserialize<T>(string json) => JsonSerializer.Deserialize<T>(json, Json);
    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Json);
    public static T Copy<T>(T value) => Deserialize<T>(Serialize(value))!;
    public static void Write<T>(string path, T value) => WriteText(path, Serialize(value));

    private static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private const string AppId = "com.coresecframe.pyclicker";

    private static string FindApplicationData()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);
        if (path.Length != 0) return path;
        return OperatingSystem.IsMacOS() ? Path.Combine(Home, "Library", "Application Support") : Path.Combine(Home, ".config");
    }

    private static string StartupPath => OperatingSystem.IsMacOS()
        ? Path.Combine(Home, "Library", "LaunchAgents", $"{AppId}.plist")
        : Path.Combine(ApplicationData, "autostart", $"{AppId}.desktop");

    public static bool StartsAtLogin => File.Exists(StartupPath);

    public static void SetStartAtLogin(bool enabled)
    {
        if (!enabled)
        {
            File.Delete(StartupPath);
            return;
        }
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("Could not find the PyClicker executable.");
        if (OperatingSystem.IsMacOS())
        {
            var bundle = new FileInfo(executable).Directory?.Parent?.Parent;
            if (bundle is null || !bundle.Name.EndsWith(".app", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Move PyClicker.app to Applications to start it at login.");
            XDocument plist = new(new XDeclaration("1.0", "UTF-8", null),
                new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
                new XElement("plist", new XAttribute("version", "1.0"), new XElement("dict",
                    new XElement("key", "Label"), new XElement("string", AppId),
                    new XElement("key", "ProgramArguments"), new XElement("array",
                        new XElement("string", "/usr/bin/open"), new XElement("string", "-a"), new XElement("string", bundle.FullName)),
                    new XElement("key", "RunAtLoad"), new XElement("true"))));
            WriteText(StartupPath, plist.Declaration + "\n" + plist);
        }
        else
        {
            string argument = executable.Replace("\\", "\\\\").Replace("\"", "\\\"")
                .Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%");
            argument = argument.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\r", "\\r");
            WriteText(StartupPath, $"[Desktop Entry]\nType=Application\nName=PyClicker\nExec=\"{argument}\"\nTerminal=false\n");
        }
    }
}

internal sealed record Preferences(bool DarkMode = false, bool MinimizeToTray = true);
