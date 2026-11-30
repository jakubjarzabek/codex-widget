using System.Windows.Media;
using CodexUsage;

namespace CodexWidget;

/// <summary>Stable model -> colour slot assignment shared by all tabs and measures.</summary>
public sealed class ModelPalette
{
    public const int OtherSlot = 8;
    private static readonly Brush[] Brushes = Make(
        "#338ced", "#e76624", "#00a888", "#d28e05", "#e24d8b", "#0aac23", "#9887ef", "#eb6263", "#9aa0a6");

    private readonly Dictionary<string, int> _slots = new(StringComparer.Ordinal);

    private static Brush[] Make(params string[] hex)
    {
        var r = new Brush[hex.Length];
        for (int i = 0; i < hex.Length; i++)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex[i]));
            b.Freeze();
            r[i] = b;
        }
        return r;
    }

    public static Brush BrushForSlot(int slot) => Brushes[Math.Clamp(slot, 0, OtherSlot)];

    public void Update(IEnumerable<ModelUsage> models)
    {
        var max = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var m in models)
            max[m.Model] = max.TryGetValue(m.Model, out var t) ? Math.Max(t, m.TotalTokens) : m.TotalTokens;
        foreach (var k in _slots.Keys.ToList())
            if (!max.ContainsKey(k)) _slots.Remove(k);
        var used = new HashSet<int>(_slots.Values);
        foreach (var kv in max.Where(kv => !_slots.ContainsKey(kv.Key))
                     .OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal))
        {
            int free = 0;
            while (free < OtherSlot && used.Contains(free)) free++;
            if (free >= OtherSlot) continue; // stays Other (not stored, may claim a slot later)
            used.Add(free);
            _slots[kv.Key] = free;
        }
    }

    public int Slot(string model) => _slots.TryGetValue(model, out var s) ? s : OtherSlot;

    public Brush For(string model) => Brushes[Slot(model)];
}
