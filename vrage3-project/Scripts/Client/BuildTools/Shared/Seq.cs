// FNS Build Tools (vanilla mod): the few LINQ operators the plugin's shared maths uses. Keen's SDK Builder compiles mod
// scripts without System.Linq, so these extension methods (same names and semantics, sorts are stable) let the files in
// this folder stay near-verbatim copies of the plugin's.
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;

namespace Farvane.BuildTools.Mod;

/// <summary>A key and its items, in first-seen order.</summary>
internal sealed class SeqGroup<TKey, T> : IEnumerable<T>
{
    private readonly List<T> _items = new List<T>();

    public SeqGroup(TKey key) => Key = key;

    public TKey Key { get; }

    public void Add(T item) => _items.Add(item);

    public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}

/// <summary>A sequence with sort keys; ties keep their original order.</summary>
internal sealed class SeqOrdered<T> : IEnumerable<T>
{
    private readonly IEnumerable<T> _source;
    private readonly List<Comparison<T>> _keys;

    public SeqOrdered(IEnumerable<T> source, List<Comparison<T>> keys)
    {
        _source = source;
        _keys = keys;
    }

    public SeqOrdered<T> Then(Comparison<T> key) => new SeqOrdered<T>(_source, new List<Comparison<T>>(_keys) { key });

    public IEnumerator<T> GetEnumerator()
    {
        var rows = new List<KeyValuePair<int, T>>();
        foreach (T item in _source)
            rows.Add(new KeyValuePair<int, T>(rows.Count, item));

        rows.Sort((a, b) =>
        {
            foreach (Comparison<T> key in _keys)
            {
                int c = key(a.Value, b.Value);
                if (c != 0)
                    return c;
            }

            return a.Key.CompareTo(b.Key);
        });
        foreach (KeyValuePair<int, T> row in rows)
            yield return row.Value;
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>LINQ-named extension methods.</summary>
internal static class Seq
{
    public static IEnumerable<T> Where<T>(this IEnumerable<T> source, Func<T, bool> test)
    {
        foreach (T item in source)
            if (test(item))
                yield return item;
    }

    public static IEnumerable<R> Select<T, R>(this IEnumerable<T> source, Func<T, R> map)
    {
        foreach (T item in source)
            yield return map(item);
    }

    public static IEnumerable<R> Select<T, R>(this IEnumerable<T> source, Func<T, int, R> map)
    {
        int i = 0;
        foreach (T item in source)
            yield return map(item, i++);
    }

    public static IEnumerable<R> SelectMany<T, R>(this IEnumerable<T> source, Func<T, IEnumerable<R>> map)
    {
        foreach (T item in source)
            foreach (R inner in map(item))
                yield return inner;
    }

    public static IEnumerable<T> Concat<T>(this IEnumerable<T> first, IEnumerable<T> second)
    {
        foreach (T item in first)
            yield return item;

        foreach (T item in second)
            yield return item;
    }

    public static IEnumerable<T> Take<T>(this IEnumerable<T> source, int count)
    {
        if (count <= 0)
            yield break;

        foreach (T item in source)
        {
            yield return item;
            if (--count == 0)
                yield break;
        }
    }

    public static IEnumerable<T> Skip<T>(this IEnumerable<T> source, int count)
    {
        foreach (T item in source)
            if (count-- <= 0)
                yield return item;
    }

    public static IEnumerable<T> Distinct<T>(this IEnumerable<T> source)
    {
        var seen = new HashSet<T>();
        foreach (T item in source)
            if (seen.Add(item))
                yield return item;
    }

    public static List<T> ToList<T>(this IEnumerable<T> source) => new List<T>(source);

    public static T[] ToArray<T>(this IEnumerable<T> source) => new List<T>(source).ToArray();

    public static HashSet<T> ToHashSet<T>(this IEnumerable<T> source) => new HashSet<T>(source);

    public static bool Any<T>(this IEnumerable<T> source)
    {
        foreach (T _ in source)
            return true;

        return false;
    }

    public static bool Any<T>(this IEnumerable<T> source, Func<T, bool> test)
    {
        foreach (T item in source)
            if (test(item))
                return true;

        return false;
    }

    public static bool All<T>(this IEnumerable<T> source, Func<T, bool> test)
    {
        foreach (T item in source)
            if (!test(item))
                return false;

        return true;
    }

    public static int Count<T>(this IEnumerable<T> source)
    {
        int n = 0;
        foreach (T _ in source)
            n++;

        return n;
    }

    public static int Count<T>(this IEnumerable<T> source, Func<T, bool> test)
    {
        int n = 0;
        foreach (T item in source)
            if (test(item))
                n++;

        return n;
    }

    public static int Sum<T>(this IEnumerable<T> source, Func<T, int> value)
    {
        int sum = 0;
        foreach (T item in source)
            sum += value(item);

        return sum;
    }

    public static double Sum<T>(this IEnumerable<T> source, Func<T, double> value)
    {
        double sum = 0;
        foreach (T item in source)
            sum += value(item);

        return sum;
    }

    public static int Min<T>(this IEnumerable<T> source, Func<T, int> value)
    {
        int best = int.MaxValue;
        foreach (T item in source)
            best = Math.Min(best, value(item));

        return best;
    }

    public static int Max<T>(this IEnumerable<T> source, Func<T, int> value)
    {
        int best = int.MinValue;
        foreach (T item in source)
            best = Math.Max(best, value(item));

        return best;
    }

    public static T First<T>(this IEnumerable<T> source)
    {
        foreach (T item in source)
            return item;

        throw new InvalidOperationException("The sequence is empty");
    }

    public static IEnumerable<SeqGroup<TKey, T>> GroupBy<T, TKey>(this IEnumerable<T> source, Func<T, TKey> key) where TKey : notnull
    {
        var groups = new Dictionary<TKey, SeqGroup<TKey, T>>();
        var order = new List<SeqGroup<TKey, T>>();
        foreach (T item in source)
        {
            TKey k = key(item);
            if (!groups.TryGetValue(k, out SeqGroup<TKey, T>? group))
            {
                groups[k] = group = new SeqGroup<TKey, T>(k);
                order.Add(group);
            }

            group.Add(item);
        }

        return order;
    }

    public static SeqOrdered<T> OrderBy<T, TKey>(this IEnumerable<T> source, Func<T, TKey> key, IComparer<TKey>? comparer = null) =>
        new SeqOrdered<T>(source, new List<Comparison<T>> { By(key, comparer, 1) });

    public static SeqOrdered<T> OrderByDescending<T, TKey>(this IEnumerable<T> source, Func<T, TKey> key, IComparer<TKey>? comparer = null) =>
        new SeqOrdered<T>(source, new List<Comparison<T>> { By(key, comparer, -1) });

    public static SeqOrdered<T> ThenBy<T, TKey>(this SeqOrdered<T> source, Func<T, TKey> key, IComparer<TKey>? comparer = null) =>
        source.Then(By(key, comparer, 1));

    private static Comparison<T> By<T, TKey>(Func<T, TKey> key, IComparer<TKey>? comparer, int sign)
    {
        IComparer<TKey> order = comparer ?? Comparer<TKey>.Default;
        return (a, b) => sign * Math.Sign(order.Compare(key(a), key(b)));
    }
}
