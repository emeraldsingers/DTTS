using System.Text.Json;
using System.Text.Json.Nodes;
using DiffTTS.Core.Voices;

namespace DiffTTS.Core.Components;

/// <summary>
/// Edits settings.json (ToolPaths) as raw JSON, so keys this build does not know and the user's relative paths stay as they are.
/// Paths inside the home folder are stored relative to it, others absolute.
/// </summary>
public sealed class SettingsFile(string home)
{
    public string Path { get; } = System.IO.Path.Combine(home, "settings.json");

    /// <summary>Applies the bindings of a component installed at <paramref name="targetDir"/>. Returns the fields that changed.</summary>
    public IReadOnlyList<string> Apply(string targetDir, IEnumerable<SettingBinding> bindings)
    {
        var root = File.Exists(Path) ? JsonNode.Parse(File.ReadAllText(Path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })?.AsObject() ?? new JsonObject() : new JsonObject();
        var changed = new List<string>();
        foreach (var binding in bindings)
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(targetDir, binding.Path));
            if (Apply(root, binding, full))
            {
                changed.Add(binding.Key is null ? binding.Field : $"{binding.Field}.{binding.Key}");
            }
        }
        if (changed.Count > 0)
        {
            Directory.CreateDirectory(home);
            var temp = Path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(VoicePreset.JsonOptions));
            File.Move(temp, Path, overwrite: true);
        }
        return changed;
    }

    /// <summary>Takes the bindings of a component removed from <paramref name="targetDir"/> out of settings.json again. Returns the fields that changed.</summary>
    public IReadOnlyList<string> Remove(string targetDir, IEnumerable<SettingBinding> bindings)
    {
        if (!File.Exists(Path))
        {
            return [];
        }
        var root = JsonNode.Parse(File.ReadAllText(Path), null, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip })?.AsObject() ?? new JsonObject();
        var changed = new List<string>();
        foreach (var binding in bindings)
        {
            var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(targetDir, binding.Path));
            if (Remove(root, binding, full))
            {
                changed.Add(binding.Key is null ? binding.Field : $"{binding.Field}.{binding.Key}");
            }
        }
        if (changed.Count > 0)
        {
            var temp = Path + ".tmp";
            File.WriteAllText(temp, root.ToJsonString(VoicePreset.JsonOptions));
            File.Move(temp, Path, overwrite: true);
        }
        return changed;
    }

    private bool Remove(JsonObject root, SettingBinding binding, string full)
    {
        if (binding.Mode == BindingMode.Add)
        {
            if (root[binding.Field] is not JsonArray list)
            {
                return false;
            }
            var found = list.FirstOrDefault(item => item is JsonValue v && v.TryGetValue<string>(out var s) && Same(s, full));
            return found is not null && list.Remove(found);
        }
        var holder = root;
        if (binding.Key is not null)
        {
            if (root[binding.Field] is not JsonObject map)
            {
                return false;
            }
            holder = map;
        }
        var name = binding.Key ?? binding.Field;
        if (holder[name] is JsonValue current && current.TryGetValue<string>(out var existing) && Same(existing, full))
        {
            holder.Remove(name);
            if (binding.Key is not null && holder.Count == 0)
            {
                root.Remove(binding.Field);
            }
            return true;
        }
        return false;
    }

    private bool Apply(JsonObject root, SettingBinding binding, string full)
    {
        if (binding.Mode == BindingMode.Add)
        {
            var list = root[binding.Field] as JsonArray;
            if (list is null)
            {
                list = [];
                root[binding.Field] = list;
            }
            if (list.Any(item => item is JsonValue v && v.TryGetValue<string>(out var s) && Same(s, full)))
            {
                return false;
            }
            list.Add(Format(full));
            return true;
        }
        var holder = root;
        if (binding.Key is not null)
        {
            if (root[binding.Field] is not JsonObject map)
            {
                map = [];
                root[binding.Field] = map;
            }
            holder = map;
        }
        var name = binding.Key ?? binding.Field;
        if (holder[name] is JsonValue current && current.TryGetValue<string>(out var existing) && Same(existing, full))
        {
            return false;
        }
        holder[name] = Format(full);
        return true;
    }

    private bool Same(string stored, string full) =>
        string.Equals(System.IO.Path.GetFullPath(stored, home).TrimEnd('/', '\\'), full.TrimEnd('/', '\\'), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private string Format(string full)
    {
        var relative = System.IO.Path.GetRelativePath(home, full);
        return relative.StartsWith("..", StringComparison.Ordinal) || System.IO.Path.IsPathRooted(relative) ? full : relative.Replace('\\', '/');
    }
}
