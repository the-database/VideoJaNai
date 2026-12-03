using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// Also compiled into VideoJaNaiUpdater (linked, so the updater keeps no reference on Core): keep it
// self-contained.
namespace VideoJaNai.Core
{
    // The updater's components.json at a tree's root: "installed" (pack -> version), written once the
    // updater's hardware setup ran, and "declined" (components the user turned down: "tensorrt").
    // A file without "installed" (only a decline, written before any setup) records no packs: they
    // are still inferred from disk, and the setup still counts as not run.
    public static class ComponentsFile
    {
        public const string FileName = "components.json";

        public static string PathIn(string root) => Path.Join(root, FileName);

        // The file's text, or null when it's missing or can't be read.
        public static string? TryRead(string path)
        {
            try
            {
                return File.Exists(path) ? File.ReadAllText(path) : null;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // The packs it records, or null when it records none (no file, unreadable, or a decline only).
        public static Dictionary<string, string>? ReadInstalled(string? json)
        {
            if (json is null)
            {
                return null;
            }
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                    !doc.RootElement.TryGetProperty("installed", out var installed) || installed.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }
                var packs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var e in installed.EnumerateObject())
                {
                    packs[e.Name] = e.Value.ValueKind == JsonValueKind.String ? e.Value.GetString() ?? "" : "";
                }
                return packs;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        public static HashSet<string> ReadDeclined(string? json)
        {
            var declined = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (json is null)
            {
                return declined;
            }
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("declined", out var d) && d.ValueKind == JsonValueKind.Array)
                {
                    foreach (var e in d.EnumerateArray())
                    {
                        if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } name)
                        {
                            declined.Add(name);
                        }
                    }
                }
            }
            catch (JsonException)
            {
                // an unreadable file declines nothing
            }
            return declined;
        }

        // Whether the updater's hardware setup ran on this tree (the file records the packs).
        public static bool SetupRan(string root) => ReadInstalled(TryRead(PathIn(root))) is not null;

        public static bool TensorRtDeclined(string root) => ReadDeclined(TryRead(PathIn(root))).Contains(TensorRtChoice.Alias);

        // The file's text: installed null leaves "installed" out (nothing recorded yet).
        public static string Write(IReadOnlyDictionary<string, string>? installed, IEnumerable<string> declined)
        {
            // written by hand, not serialized: the command line is compiled ahead of time
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                if (installed is not null)
                {
                    w.WriteStartObject("installed");
                    foreach (var (name, version) in installed)
                    {
                        w.WriteString(name, version);
                    }
                    w.WriteEndObject();
                }
                w.WriteStartArray("declined");
                foreach (var name in declined.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
                {
                    w.WriteStringValue(name);
                }
                w.WriteEndArray();
                w.WriteEndObject();
            }
            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        // The file's new text after a change to TensorRT's mark, or null when there's nothing to write
        // (no change, or taking back a mark on a tree without a file). Its "installed" stays as it
        // is: a tree without one gets the mark alone, so its packs are still inferred from disk.
        public static string? WithTensorRtChange(string? json, bool? change) =>
            change is null || (json is null && change == false)
                ? null
                : Write(ReadInstalled(json), WithTensorRt(ReadDeclined(json), change));

        // The declined marks with a change to TensorRT's (true: declined, false: taken back, null: none).
        public static HashSet<string> WithTensorRt(IEnumerable<string> declined, bool? change)
        {
            var result = new HashSet<string>(declined, StringComparer.OrdinalIgnoreCase);
            if (change == true)
            {
                result.Add(TensorRtChoice.Alias);
            }
            else if (change == false)
            {
                result.Remove(TensorRtChoice.Alias);
            }
            return result;
        }
    }

    // The TensorRT component as one choice for the updater: "tensorrt" in --include, --exclude and
    // --decline stands for its packs (every trt-* pack: the runtime, the builder packs, trt-rtx), and
    // the declined mark keeps --auto from installing them. tensorRtRequired: CUDA can't run without
    // TensorRT on this platform (Platform.CudaNeedsTensorRt), so TensorRT can't be declined there.
    // offByDefault: an NVIDIA GPU here runs the built-in CUDA kernels (compute capability 8.0+,
    // GeForce RTX 30 and newer), which run every default model, so TensorRT is optional and off
    // unless asked for, as if declined; RTX 20 / GTX 16 series alone need it, so it's on by default.
    public static class TensorRtChoice
    {
        public const string Alias = "tensorrt";

        public static bool Group(string pack) => pack.StartsWith("trt-", StringComparison.OrdinalIgnoreCase);

        static bool IsAlias(string name) => name.Equals(Alias, StringComparison.OrdinalIgnoreCase);

        // Declined counts while TensorRT's runtime isn't installed: once it is, its packs stay current.
        public static bool Declined(IEnumerable<string> declined, IReadOnlyDictionary<string, string> installed) =>
            declined.Any(IsAlias) && !installed.ContainsKey("trt-runtime");

        // TensorRT is off: its runtime isn't installed, and the user turned it down or it's off by
        // default here. An install that has it keeps it current either way.
        public static bool Off(IEnumerable<string> declined, IReadOnlyDictionary<string, string> installed, bool offByDefault) =>
            (declined.Any(IsAlias) || offByDefault) && !installed.ContainsKey("trt-runtime");

        // Whether --auto installs (or keeps current) a pack without being asked: an installed one, or
        // one matched to this hardware (rec), a TensorRT one only while TensorRT isn't Off.
        public static bool Preselect(string pack, IReadOnlyDictionary<string, string> installed, IEnumerable<string> rec,
                                     IEnumerable<string> declined, bool offByDefault) =>
            installed.ContainsKey(pack) ||
            (rec.Contains(pack, StringComparer.OrdinalIgnoreCase) && !(Group(pack) && Off(declined, installed, offByDefault)));

        // --auto's --include / --exclude with the alias expanded and the declined mark applied:
        // include tensorrt takes the TensorRT packs this hardware needs (rec); exclude tensorrt leaves
        // out every TensorRT pack (installed ones are kept, just not updated); declined, or off by
        // default (Off), leaves out the ones that aren't installed.
        public static (HashSet<string> Include, HashSet<string> Exclude) AutoChoices(
            IEnumerable<string> autoInclude, IEnumerable<string> autoExclude, IEnumerable<string> published,
            IEnumerable<string> rec, IReadOnlyDictionary<string, string> installed, IEnumerable<string> declined,
            bool offByDefault = false)
        {
            var include = new HashSet<string>(autoInclude.Where(n => !IsAlias(n)), StringComparer.OrdinalIgnoreCase);
            var exclude = new HashSet<string>(autoExclude.Where(n => !IsAlias(n)), StringComparer.OrdinalIgnoreCase);
            if (autoInclude.Any(IsAlias))
            {
                include.UnionWith(rec.Where(Group));
            }
            if (autoExclude.Any(IsAlias))
            {
                exclude.UnionWith(published.Where(Group));
                include.ExceptWith(exclude);
            }
            else if (Off(declined, installed, offByDefault))
            {
                exclude.UnionWith(published.Where(n => Group(n) && !installed.ContainsKey(n) && !include.Contains(n)));
            }
            return (include, exclude);
        }

        // The change an --auto run makes to the mark: --exclude tensorrt declines it, --include of it
        // (or of a TensorRT pack) takes that back.
        public static bool? AutoChange(IEnumerable<string> autoInclude, IEnumerable<string> autoExclude, bool tensorRtRequired) =>
            autoExclude.Any(IsAlias) ? (tensorRtRequired ? null : true)
            : autoInclude.Any(n => IsAlias(n) || Group(n)) ? false
            : null;

        // --decline tensorrt
        public static bool? DeclineChange(bool tensorRtRequired) => tensorRtRequired ? null : true;

        // --install of a pack: a TensorRT pack takes a decline back.
        public static bool? InstallChange(string pack) => Group(pack) ? false : null;

        // --remove of a pack: removing TensorRT's runtime declines it, so an update doesn't bring it back.
        public static bool? RemoveChange(string pack, bool tensorRtRequired) =>
            pack.Equals("trt-runtime", StringComparison.OrdinalIgnoreCase) && !tensorRtRequired ? true : null;
    }
}
