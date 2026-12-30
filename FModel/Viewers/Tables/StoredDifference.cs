using System;
using System.Collections.Generic;
using System.Linq;
using CUE4Parse.UE4;
using CUE4Parse.UE4.Assets.Objects;

namespace FModel.Viewers.Tables;

/// <summary>
/// A class stores only what differs from its parent, and that goes for the inside of structs, static arrays, sets and maps too
/// (FMapProperty::SerializeItem): one entry removed from a map of seven is stored as an empty map and the key to remove. This puts the
/// whole value together again. Arrays are always stored whole.
/// </summary>
internal static class StoredDifference
{
    /// <summary>Whether a stored value can be only a part of the whole.</summary>
    public static bool IsPart(object stored) => stored is PartialValue || TableFormat.Unwrap(stored) is FStructFallback or StaticArray or UScriptSet or UScriptMap;

    /// <summary>What a class stores, on top of its parent's whole value.</summary>
    public static object Apply(object stored, object parent, TableFormat format)
    {
        var (own, before) = (TableFormat.Unwrap(stored), TableFormat.Unwrap(parent));
        if (before is null or UnreadValue) return stored;
        switch (own)
        {
            case FStructFallback when before is IUStruct:
                var members = TableFormat.Members(before).ToList();
                foreach (var (name, value) in TableFormat.Members(own))
                {
                    var at = members.FindIndex(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (at < 0) members.Add((name, value));
                    else members[at] = (members[at].Name, Apply(value, members[at].Value, format));
                }
                return new JmapStruct(members.ToArray());
            case StaticArray array when before is StaticArray whole:
                var elements = whole.Indices.Zip(whole.Values).ToDictionary(e => e.First, e => e.Second);
                foreach (var (index, value) in array.Indices.Zip(array.Values)) elements[index] = Apply(value, elements.GetValueOrDefault(index), format);
                var order = elements.Keys.Order().ToArray();
                return new StaticArray(order.Select(i => elements[i]).ToArray(), order);
            // Only element 0 is stored, which looks like a single value.
            case not StaticArray when before is StaticArray:
                return Apply(new StaticArray([stored]), before, format);
            case UScriptSet set when before is UScriptSet or ValueSet or object[]:
                return new ValueSet(Merge(Items(before).Select(i => (i, i)), set.RemovedElements, set.Properties.Select(p => ((object) p, (object) p))).Select(i => i.Value).ToArray());
            case UScriptMap map when before is UScriptMap or JmapMap:
                var pairs = before is JmapMap jmap ? jmap.Pairs : ((UScriptMap) before).Properties.Select(p => ((object) p.Key, (object) p.Value));
                return new JmapMap(Merge(pairs, map.RemovedKeys, map.Properties.Select(p => ((object) p.Key, (object) p.Value))));
            default:
                return stored;
        }

        static IEnumerable<object> Items(object set) => set switch { UScriptSet s => s.Properties, ValueSet s => s.Items, _ => (object[]) set };

        // Keys are the same if they read the same: they can come from a package or from a .jmap.
        (object Key, object Value)[] Merge(IEnumerable<(object Key, object Value)> parents, IEnumerable<object> removed, IEnumerable<(object Key, object Value)> added)
        {
            var result = parents.Select(p => (Text: format.Display(p.Key), Pair: p)).ToList();
            foreach (var text in (removed ?? []).Select(k => format.Display(k))) result.RemoveAll(r => Same(r.Text, text));
            foreach (var pair in added)
            {
                var text = format.Display(pair.Key);
                var at = result.FindIndex(r => Same(r.Text, text));
                if (at < 0) result.Add((text, pair));
                else result[at] = (text, pair);
            }
            return result.Select(r => r.Pair).ToArray();
        }

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }
}
