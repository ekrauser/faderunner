using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Faderunner.Core.Midi;
using Faderunner.Core.Mixing;
using Faderunner.Core.Protocol;

namespace Faderunner.Core.Settings;

/// <summary>
/// config.json on disk. It is the only store, and it may be edited by hand while the app
/// runs: each change reads the file as it then is, alters what was asked for and nothing
/// else, and replaces the file in one step. Keys this version does not know are kept.
///
/// A file that cannot be understood is never written to. A file with comments is copied
/// beside itself before the first write, because the JSON library cannot keep them.
/// Not thread-safe: use it from one thread.
/// </summary>
public sealed class SettingsFile(string path, Action<string>? log = null)
{
    private static readonly JsonDocumentOptions Reading = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions Writing = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly (string Word, LedMode Mode)[] LedWords =
    [
        ("off", LedMode.Off), ("on", LedMode.On), ("slow", LedMode.BlinkSlow), ("fast", LedMode.BlinkFast), ("pulse", LedMode.Pulse),
    ];

    private const string HomeKey = "homeAssistant";
    private const string MidiKey = "midi";

    private readonly Action<string> log = log ?? (_ => { });

    public string FilePath { get; } = path;

    /// <summary>What is in force. The defaults until <see cref="Load"/>, or where the file could not be read.</summary>
    public AppSettings Current { get; private set; } = new();

    /// <summary>Why the file cannot be used, for the person who has to mend it; null when it can.</summary>
    public string? Problem { get; private set; }

    /// <summary>The copy that was made of a file with comments, by this run of the app.</summary>
    public string? CommentsKeptIn { get; private set; }

    public AppSettings Load()
    {
        if (TryRead(out JsonObject? root, out _) && TryParse(root, out AppSettings? settings))
        {
            Current = settings;
            log($"Config loaded: {Current.Pins.Count} pin(s), {Current.Ignore.Count} ignored, LED brightness {Current.Led.Brightness}.");
        }
        else
        {
            log("Config could not be read, so it is left as it is: " + Problem);
        }
        return Current;
    }

    /// <summary>
    /// Makes a change and writes it down. The change is in force even when it cannot be
    /// written; the return value and <see cref="Problem"/> say whether it was.
    /// </summary>
    public bool Update(Func<AppSettings, AppSettings> change)
    {
        if (!TryRead(out JsonObject? root, out bool comments) || !TryParse(root, out AppSettings? onDisk))
        {
            Current = change(Current);
            return false;
        }
        Current = change(onDisk);
        try
        {
            Merge(root, onDisk, Current);
            if (comments)
            {
                CommentsKeptIn = KeepComments();
                log("Config had comments, which cannot be kept when it is written. The old file is " + CommentsKeptIn);
            }
            Replace(root.ToJsonString(Writing) + "\n");
            Problem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = "It could not be written: " + ex.Message;
            log("Config could not be written: " + ex.Message);
            return false;
        }
    }

    private bool TryRead([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out JsonObject? root, out bool comments)
    {
        root = null;
        comments = false;
        try
        {
            if (!File.Exists(FilePath))
            {
                root = new JsonObject(new JsonNodeOptions { PropertyNameCaseInsensitive = true });
                return true;
            }
            byte[] bytes = File.ReadAllBytes(FilePath);
            ReadOnlySpan<byte> text = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble) ? bytes.AsSpan(3) : bytes;
            comments = HasComments(text);
            JsonNode? node = JsonNode.Parse(text, new JsonNodeOptions { PropertyNameCaseInsensitive = true }, Reading);
            root = node as JsonObject;
            if (root is null)
            {
                Problem = "It is not a JSON object, { ... }.";
                return false;
            }
            _ = root.Count; // finds a key that is there twice
            return true;
        }
        catch (JsonException ex)
        {
            Problem = ex.LineNumber is long line
                ? FormattableString.Invariant($"Line {line + 1} is not valid JSON.")
                : "It is not valid JSON. " + ex.Message;
        }
        catch (ArgumentException)
        {
            Problem = "A key is there twice.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Problem = "It could not be opened: " + ex.Message;
        }
        return false;
    }

    private static bool HasComments(ReadOnlySpan<byte> text)
    {
        var reader = new Utf8JsonReader(text, new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.Comment)
            {
                return true;
            }
        }
        return false;
    }

    // ---- From the file --------------------------------------------------------------

    private bool TryParse(JsonObject root, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out AppSettings? settings)
    {
        settings = null;
        string at = string.Empty;
        try
        {
            at = "pins";
            var pins = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in Object(root, at))
            {
                pins[key] = value!.GetValue<int>();
            }
            at = "ignore";
            string[] ignore = root[at] is JsonNode list ? list.AsArray().Select(item => item!.GetValue<string>()).ToArray() : [];
            at = "faders";
            var faders = new Dictionary<int, string>();
            foreach (var (key, value) in Object(root, at))
            {
                if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int fader)
                    && fader is >= 1 and < ProtocolConstants.Channels)
                {
                    faders[fader] = value!.GetValue<string>();
                }
            }
            at = "names";
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in Object(root, at))
            {
                names[key] = value!.GetValue<string>();
            }
            at = "ledBrightness";
            int brightness = root[at]?.GetValue<int>() ?? LedLook.Default.Brightness;
            at = "ledLiveBrightness";
            int live = root[at]?.GetValue<int>() ?? LedLook.Default.LiveBrightness;
            at = "ledMuted";
            LedMode whileMuted = Led(root[at], LedLook.Default.Muted);
            at = "ledLive";
            LedMode whileLive = Led(root[at], LedLook.Default.Live);
            at = "meters";
            bool meters = root[at]?.GetValue<bool>() ?? true;
            at = "nowPlaying";
            bool nowPlaying = root[at]?.GetValue<bool>() ?? true;
            at = HomeKey;
            var home = new HomeSettings();
            if (root[at] is JsonNode node)
            {
                JsonObject its = node.AsObject();
                int port = its["port"]?.GetValue<int>() ?? HomeSettings.DefaultPort;
                home = new HomeSettings(
                    its["broker"]?.GetValue<string>().Trim() ?? string.Empty,
                    port is >= 1 and <= 65535 ? port : throw new FormatException("port"),
                    its["login"]?.GetValue<string>().Trim() ?? string.Empty);
            }
            at = MidiKey;
            MidiSettings midi = root[at] is JsonNode said ? Midi(said.AsObject()) : new MidiSettings();

            settings = new AppSettings
            {
                Pins = pins,
                Ignore = ignore,
                Faders = faders,
                Names = names,
                Led = new LedLook(whileMuted, whileLive, Math.Clamp(brightness, 0, 100), Math.Clamp(live, 0, 100)),
                Meters = meters,
                NowPlaying = nowPlaying,
                Home = home,
                Midi = midi,
            };
            Problem = null;
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or NullReferenceException or ArgumentException or OverflowException)
        {
            Problem = $"\"{at}\" does not hold what it should.";
            return false;
        }
    }

    private static IEnumerable<KeyValuePair<string, JsonNode?>> Object(JsonObject root, string key) =>
        root[key] is JsonNode node ? node.AsObject() : [];

    private static MidiSettings Midi(JsonObject its)
    {
        static int Number(JsonNode? node, int usual, int least, int most) =>
            node is null ? usual : node.GetValue<int>() is int number && number >= least && number <= most ? number : throw new FormatException("number");

        var midi = new MidiSettings();
        midi = midi with { Channel = Number(its["channel"], midi.Channel, 1, 16) };
        foreach (var (key, value) in Object(its, "controls"))
        {
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out int which) && which >= 1 && which <= midi.Controls.Count)
            {
                MidiControl usual = midi.Controls[which - 1];
                JsonObject one = value!.AsObject();
                midi = midi.With(which - 1, new MidiControl(
                    one["name"]?.GetValue<string>() ?? usual.Name,
                    Number(one["lever"], usual.Lever, 0, MidiControl.MaxNumber),
                    Number(one["button"], usual.Button, 0, MidiControl.MaxNumber)));
            }
        }
        return midi;
    }

    private static LedMode Led(JsonNode? node, LedMode usual)
    {
        if (node is null)
        {
            return usual;
        }
        string word = node.GetValue<string>();
        foreach ((string known, LedMode mode) in LedWords)
        {
            if (string.Equals(known, word, StringComparison.OrdinalIgnoreCase))
            {
                return mode;
            }
        }
        throw new FormatException(word);
    }

    // ---- To the file ----------------------------------------------------------------

    /// <summary>Only the keys whose value has changed are touched.</summary>
    private static void Merge(JsonObject root, AppSettings before, AppSettings after)
    {
        if (!SameMap(before.Pins, after.Pins))
        {
            root["pins"] = Map(after.Pins, value => JsonValue.Create(value));
        }
        if (!before.Ignore.SequenceEqual(after.Ignore))
        {
            root["ignore"] = new JsonArray(after.Ignore.Select(key => (JsonNode?)JsonValue.Create(key)).ToArray());
        }
        if (!SameMap(before.Faders, after.Faders))
        {
            root["faders"] = Map(after.Faders, value => JsonValue.Create(value));
        }
        if (!SameMap(before.Names, after.Names))
        {
            root["names"] = Map(after.Names, value => JsonValue.Create(value));
        }
        if (before.Led.Brightness != after.Led.Brightness)
        {
            root["ledBrightness"] = after.Led.Brightness;
        }
        if (before.Led.LiveBrightness != after.Led.LiveBrightness)
        {
            root["ledLiveBrightness"] = after.Led.LiveBrightness;
        }
        if (before.Led.Muted != after.Led.Muted)
        {
            root["ledMuted"] = Word(after.Led.Muted);
        }
        if (before.Led.Live != after.Led.Live)
        {
            root["ledLive"] = Word(after.Led.Live);
        }
        if (before.Meters != after.Meters)
        {
            root["meters"] = after.Meters;
        }
        if (before.NowPlaying != after.NowPlaying)
        {
            root["nowPlaying"] = after.NowPlaying;
        }
        if (before.Home != after.Home)
        {
            // Whatever else is in there is not this app's to drop.
            JsonObject its = root[HomeKey] as JsonObject ?? new JsonObject();
            its["broker"] = after.Home.Broker;
            its["port"] = after.Home.Port;
            its["login"] = after.Home.Login;
            if (its.Parent is null)
            {
                root[HomeKey] = its;
            }
        }
        if (!before.Midi.Equals(after.Midi))
        {
            JsonObject its = Inside(root, MidiKey);
            if (before.Midi.Channel != after.Midi.Channel)
            {
                its["channel"] = after.Midi.Channel;
            }
            for (int i = 0; i < after.Midi.Controls.Count; i++)
            {
                MidiControl control = after.Midi.Controls[i];
                if (control != before.Midi.Controls[i])
                {
                    JsonObject one = Inside(Inside(its, "controls"), (i + 1).ToString(CultureInfo.InvariantCulture));
                    one["name"] = control.Name;
                    one["lever"] = control.Lever;
                    one["button"] = control.Button;
                }
            }
        }
    }

    /// <summary>The object under a key, put there if there is none.</summary>
    private static JsonObject Inside(JsonObject root, string key)
    {
        if (root[key] is not JsonObject its)
        {
            root[key] = its = new JsonObject();
        }
        return its;
    }

    private static string Word(LedMode mode) => LedWords.First(pair => pair.Mode == mode).Word;

    private static bool SameMap<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> a, IReadOnlyDictionary<TKey, TValue> b)
        where TKey : notnull =>
        a.Count == b.Count
        && a.All(pair => b.TryGetValue(pair.Key, out TValue? value) && EqualityComparer<TValue>.Default.Equals(pair.Value, value));

    private static JsonObject Map<TKey, TValue>(IReadOnlyDictionary<TKey, TValue> map, Func<TValue, JsonNode?> value)
        where TKey : notnull
    {
        var node = new JsonObject();
        foreach (var (key, item) in map)
        {
            node[Convert.ToString(key, CultureInfo.InvariantCulture)!] = value(item);
        }
        return node;
    }

    private string KeepComments()
    {
        string stem = Path.Combine(Path.GetDirectoryName(FilePath)!, Path.GetFileNameWithoutExtension(FilePath) + ".with-comments");
        string copy = stem + ".json";
        for (int n = 2; File.Exists(copy); n++)
        {
            copy = FormattableString.Invariant($"{stem}-{n}.json");
        }
        File.Copy(FilePath, copy);
        return copy;
    }

    /// <summary>Written beside the file and moved over it, so that it is always either the old one or the new one.</summary>
    private void Replace(string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string fresh = FilePath + ".new";
        using (var stream = new FileStream(fresh, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(Encoding.UTF8.GetBytes(text));
            stream.Flush(flushToDisk: true);
        }
        File.Move(fresh, FilePath, overwrite: true);
    }
}
