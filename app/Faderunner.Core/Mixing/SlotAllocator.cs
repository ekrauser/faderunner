namespace Faderunner.Core.Mixing;

/// <summary>One slot changed hands. A null key means empty.</summary>
public readonly record struct SlotChange(int Slot, string? OldKey, string? NewKey);

public sealed class AllocatorOptions
{
    public int SlotCount { get; init; } = 4;

    /// <summary>Program key to slot index (0-based). A pinned slot is reserved: nothing else is ever put there.</summary>
    public IReadOnlyDictionary<string, int> Pins { get; init; } = new Dictionary<string, int>();

    /// <summary>Program keys that never get a slot.</summary>
    public IReadOnlyCollection<string> Ignored { get; init; } = Array.Empty<string>();

    /// <summary>Slot indexes that programs may not use, because their fader has been given something else.</summary>
    public IReadOnlyCollection<int> Closed { get; init; } = Array.Empty<int>();
}

/// <summary>
/// Decides which program each fader controls. The rules, from docs/design.md:
/// a program takes the lowest free slot when it first plays and keeps it while it has a
/// session; slots never reshuffle; when all are held, a newcomer takes the slot of the
/// program that has been silent longest; a playing program is never evicted, and a
/// newcomer that cannot be placed waits.
/// </summary>
public sealed class SlotAllocator
{
    private sealed class Entry
    {
        public bool Active;
        public DateTimeOffset LastActive;
        public bool Waiting;
        public long WaitOrder;

        /// <summary>Put on its fader by hand: nothing evicts it until its program ends.</summary>
        public bool ByHand;
    }

    private readonly string?[] slots;
    private readonly Dictionary<string, Entry> apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, int> pins = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> ignored = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<int> reserved = new();
    private readonly HashSet<int> closed = new();
    private long waitCounter;

    public SlotAllocator(AllocatorOptions? options = null)
    {
        options ??= new AllocatorOptions();
        if (options.SlotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "SlotCount must be at least 1");
        }
        slots = new string?[options.SlotCount];
        Read(options);
    }

    private void Read(AllocatorOptions options)
    {
        pins.Clear();
        ignored.Clear();
        reserved.Clear();
        closed.Clear();
        foreach (int slot in options.Closed)
        {
            // A closed slot is a reserved one that no pin can reach.
            closed.Add(slot);
            reserved.Add(slot);
        }
        foreach (var (key, slot) in options.Pins)
        {
            if (slot >= 0 && slot < slots.Length && !closed.Contains(slot))
            {
                pins[key] = slot;
                reserved.Add(slot);
            }
        }
        foreach (string key in options.Ignored)
        {
            ignored.Add(key);
        }
    }

    public IReadOnlyList<string?> Slots => slots;

    public bool IsIgnored(string key) => ignored.Contains(key);

    /// <summary>The slot a program holds, or -1.</summary>
    public int SlotOf(string key)
    {
        for (int i = 0; i < slots.Length; i++)
        {
            if (string.Equals(slots[i], key, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    /// <summary>A program appeared or changed between playing and silent.</summary>
    public IReadOnlyList<SlotChange> Upsert(string key, bool active, DateTimeOffset now)
    {
        var changes = new List<SlotChange>();
        if (ignored.Contains(key))
        {
            return changes;
        }

        if (!apps.TryGetValue(key, out Entry? entry))
        {
            entry = new Entry();
            apps[key] = entry;
        }

        bool wasActive = entry.Active;
        entry.Active = active;
        if (active || wasActive)
        {
            // While playing this is "now"; on going silent it records when the silence began.
            entry.LastActive = now;
        }
        if (!active)
        {
            entry.Waiting = false;
        }

        if (active && SlotOf(key) < 0)
        {
            TryAssign(key, entry, changes);
        }
        ServeWaiting(changes);
        return changes;
    }

    /// <summary>A program's last session ended.</summary>
    public IReadOnlyList<SlotChange> Remove(string key)
    {
        var changes = new List<SlotChange>();
        if (!apps.Remove(key))
        {
            return changes;
        }
        int slot = SlotOf(key);
        if (slot >= 0)
        {
            AddChange(changes, slot, slots[slot], null);
            slots[slot] = null;
        }
        ServeWaiting(changes);
        return changes;
    }

    /// <summary>
    /// New rules while running. A program that may stay where it is does; one that may not
    /// is placed again by the rules. The number of slots does not change.
    /// </summary>
    public IReadOnlyList<SlotChange> Configure(AllocatorOptions options)
    {
        Read(options);
        var changes = new List<SlotChange>();
        var displaced = new List<string>();
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] is string key && !Allowed(key, i))
            {
                AddChange(changes, i, key, null);
                slots[i] = null;
                displaced.Add(key);
            }
        }
        foreach (string key in ignored)
        {
            apps.Remove(key);
        }
        foreach (string key in displaced)
        {
            if (apps.TryGetValue(key, out Entry? entry))
            {
                entry.ByHand = false;
                // A silent program takes a free place or its own; it pushes nobody out.
                if (entry.Active || pins.ContainsKey(key))
                {
                    TryAssign(key, entry, changes);
                }
                else if (FreeSlot() is int free and >= 0)
                {
                    Place(key, entry, free, changes);
                }
            }
        }
        ServeWaiting(changes);
        changes.RemoveAll(change => change.OldKey == change.NewKey);
        return changes;
    }

    /// <summary>
    /// Whether a program may be on a slot: the slot is not closed or pinned for others, and
    /// the program is not pinned elsewhere or ignored.
    /// </summary>
    public bool Allowed(string key, int slot)
    {
        if (slot < 0 || slot >= slots.Length || closed.Contains(slot) || ignored.Contains(key))
        {
            return false;
        }
        return pins.TryGetValue(key, out int pinned) ? pinned == slot : !reserved.Contains(slot);
    }

    /// <summary>
    /// Puts a program on a slot now, by hand, playing or not. If it was on another slot the
    /// two programs change places. It then keeps the slot until it ends. False, and nothing
    /// changes, for a program with no session or a slot it may not be on.
    /// </summary>
    public bool Put(string key, int slot, out IReadOnlyList<SlotChange> result)
    {
        var changes = new List<SlotChange>();
        result = changes;
        if (!Allowed(key, slot) || !apps.TryGetValue(key, out Entry? entry))
        {
            return false;
        }
        int from = SlotOf(key);
        if (from != slot)
        {
            string? occupant = slots[slot];
            if (occupant is not null && apps.TryGetValue(occupant, out Entry? other))
            {
                other.ByHand = false;
            }
            Place(key, entry, slot, changes);
            if (from >= 0)
            {
                bool swap = occupant is not null && Allowed(occupant, from);
                AddChange(changes, from, key, swap ? occupant : null);
                slots[from] = swap ? occupant : null;
            }
        }
        entry.ByHand = true;
        // Whoever lost a place and is still playing gets one by the usual rules, or waits.
        foreach (var (name, app) in apps)
        {
            if (app.Active && SlotOf(name) < 0)
            {
                Wait(app);
            }
        }
        ServeWaiting(changes);
        return true;
    }

    /// <summary>Forget everything, for example when the default output device changes.</summary>
    public IReadOnlyList<SlotChange> Reset()
    {
        var changes = new List<SlotChange>();
        for (int i = 0; i < slots.Length; i++)
        {
            if (slots[i] is not null)
            {
                AddChange(changes, i, slots[i], null);
                slots[i] = null;
            }
        }
        apps.Clear();
        waitCounter = 0;
        return changes;
    }

    private bool TryAssign(string key, Entry entry, List<SlotChange> changes)
    {
        if (pins.TryGetValue(key, out int pinned))
        {
            string? occupant = slots[pinned];
            // Only another program pinned to the same slot can be here; it yields if it is silent.
            if (occupant is null || !apps.TryGetValue(occupant, out Entry? other) || !other.Active)
            {
                Place(key, entry, pinned, changes);
                return true;
            }
            return Wait(entry);
        }

        int free = FreeSlot();
        if (free >= 0)
        {
            Place(key, entry, free, changes);
            return true;
        }

        int victim = -1;
        DateTimeOffset oldest = DateTimeOffset.MaxValue;
        for (int i = 0; i < slots.Length; i++)
        {
            if (reserved.Contains(i))
            {
                continue;
            }
            string occupant = slots[i]!;
            if (apps.TryGetValue(occupant, out Entry? other) && (other.Active || other.ByHand))
            {
                continue;
            }
            DateTimeOffset silentSince = other?.LastActive ?? DateTimeOffset.MinValue;
            if (victim < 0 || silentSince < oldest)
            {
                victim = i;
                oldest = silentSince;
            }
        }
        if (victim >= 0)
        {
            Place(key, entry, victim, changes);
            return true;
        }
        return Wait(entry);
    }

    /// <summary>The lowest slot with nothing on it that is open to any program, or -1.</summary>
    private int FreeSlot()
    {
        for (int i = 0; i < slots.Length; i++)
        {
            if (!reserved.Contains(i) && slots[i] is null)
            {
                return i;
            }
        }
        return -1;
    }

    private void Place(string key, Entry entry, int slot, List<SlotChange> changes)
    {
        AddChange(changes, slot, slots[slot], key);
        slots[slot] = key;
        entry.Waiting = false;
    }

    private bool Wait(Entry entry)
    {
        if (!entry.Waiting)
        {
            entry.Waiting = true;
            entry.WaitOrder = ++waitCounter;
        }
        return false;
    }

    private void ServeWaiting(List<SlotChange> changes)
    {
        var waiting = apps
            .Where(pair => pair.Value.Waiting)
            .OrderBy(pair => pair.Value.WaitOrder)
            .ToList();
        foreach (var (key, entry) in waiting)
        {
            if (!entry.Active)
            {
                entry.Waiting = false;
                continue;
            }
            if (SlotOf(key) < 0)
            {
                TryAssign(key, entry, changes);
            }
        }
    }

    /// <summary>Records a change, folding it into an earlier change to the same slot.</summary>
    private static void AddChange(List<SlotChange> changes, int slot, string? oldKey, string? newKey)
    {
        for (int i = 0; i < changes.Count; i++)
        {
            if (changes[i].Slot == slot)
            {
                changes[i] = changes[i] with { NewKey = newKey };
                return;
            }
        }
        changes.Add(new SlotChange(slot, oldKey, newKey));
    }
}
