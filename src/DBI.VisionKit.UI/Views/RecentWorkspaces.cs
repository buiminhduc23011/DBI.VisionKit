using System.IO;
using Microsoft.Win32;

namespace DBI.VisionKit.UI.Views;

internal sealed class RecentWorkspaces(string keyPath = @"Software\DBI\VisionKit\RecentWorkspaces")
{
    internal sealed record Entry(string FilePath)
    {
        public string Name => Path.GetFileName(FilePath);
    }

    private static IEnumerable<string> ByLastUse(RegistryKey key) =>
        key.GetValueNames().Select(path => (path,time: key.GetValue(path) as long? ?? 0))
            .OrderByDescending(entry => entry.time).ThenBy(entry => entry.path,StringComparer.OrdinalIgnoreCase)
            .Select(entry => entry.path);

    public Entry[] Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        return key == null ? [] : ByLastUse(key).Where(File.Exists).Take(10).Select(path => new Entry(path)).ToArray();
    }

    public void Remember(string file)
    {
        using var key = Registry.CurrentUser.CreateSubKey(keyPath);
        key.SetValue(Path.GetFullPath(file),DateTime.UtcNow.Ticks,RegistryValueKind.QWord);
        foreach (var old in ByLastUse(key).Skip(10).ToArray()) key.DeleteValue(old,false);
    }
}
