using ObservableCollections.Internal;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace ObservableCollections;

public class AlternateIndexList<T> : IEnumerable<T>
{
    readonly RefList<IndexedValue> list; // alternate index is ordered
    bool indexesShifted;

    public AlternateIndexList()
    {
        this.list = new();
    }

    public AlternateIndexList(IEnumerable<(int OrderedAlternateIndex, T Value)> values)
    {
        this.list = new();
        this.list.AddRange(values.Select(x => new IndexedValue(x.OrderedAlternateIndex, x.Value)));
    }

    public void UpdateAlternateIndex(int startIndex, int incr)
    {
        var span = list.AsSpan();
        // In-place index changes deliberately leave RefList.Version unchanged.
        if (incr != 0 && (uint)startIndex < (uint)span.Length) indexesShifted = true;
        for (int i = startIndex; i < span.Length; i++)
        {
            span[i].AlternateIndex += incr;
        }
    }

    public T this[int index]
    {
        get => list[index].Value;
        set => list[index].Value = value;
    }

    public int GetAlternateIndex(int index) => list[index].AlternateIndex;

    public int Count => list.Count;

    public int Insert(int alternateIndex, T value)
    {
        var index = list.BinarySearch(alternateIndex);
        if (index < 0)
        {
            index = ~index;
        }
        list.Insert(index, new(alternateIndex, value));
        UpdateAlternateIndex(index + 1, 1);
        return index;
    }

    public int InsertRange(int startingAlternateIndex, IEnumerable<T> values)
    {
        var index = list.BinarySearch(startingAlternateIndex);
        if (index < 0)
        {
            index = ~index;
        }

        var originalCount = list.Count;
        var version = list.Version;
        var previouslyShifted = indexesShifted;
        indexesShifted = false;
        InsertIterator? iter = null;
        try
        {
            using (iter = new InsertIterator(startingAlternateIndex, values))
            {
                list.InsertRange(index, iter);
            }
        }
        catch
        {
            // RefList increments its version once per insert. Only shift an untouched
            // suffix, and only if all its alternate indexes can still fit in an int.
            var count = iter?.ConsumedCount ?? 0;
            if (count > 0 && index < originalCount && !indexesShifted &&
                list.Count - originalCount == count && list.Version == unchecked(version + count) &&
                list[list.Count - 1].AlternateIndex <= int.MaxValue - count)
            {
                UpdateAlternateIndex(index + count, count);
            }
            throw;
        }
        finally
        {
            // A nested InsertRange must not erase an earlier shift in its caller.
            indexesShifted |= previouslyShifted;
        }
        UpdateAlternateIndex(index + iter.ConsumedCount, iter.ConsumedCount);
        return index;
    }

    public int Remove(T value)
    {
        var index = IndexOfValue(value);
        if (index != -1)
        {
            list.RemoveAt(index);
            UpdateAlternateIndex(index, -1);
        }
        return index;
    }

    public int RemoveAt(int alternateIndex)
    {
        var index = list.BinarySearch(alternateIndex);
        if (index >= 0)
        {
            list.RemoveAt(index);
            UpdateAlternateIndex(index, -1);
        }
        else
        {
            throw new InvalidOperationException("Index was not found. AlternateIndex:" + alternateIndex);
        }
        return index;
    }

    public int RemoveRange(int alternateIndex, int count)
    {
        var index = list.BinarySearch(alternateIndex);
        if (index < 0)
        {
            index = ~index;
        }

        list.RemoveRange(index, count);
        UpdateAlternateIndex(index, -count);
        return index;
    }

    public bool TryGetAtAlternateIndex(int alternateIndex, [MaybeNullWhen(true)] out T value)
    {
        var index = list.BinarySearch(alternateIndex);
        if (index < 0)
        {
            value = default!;
            return false;
        }
        value = list[index].Value!;
        return true;
    }

    public bool TrySetAtAlternateIndex(int alternateIndex, T value, out int setIndex)
    {
        setIndex = list.BinarySearch(alternateIndex);
        if (setIndex < 0)
        {
            return false;
        }
        list[setIndex].Value = value;
        return true;
    }

    /// <summary>NOTE: when replace successfully, list has been sorted.</summary>
    public bool TryReplaceAlternateIndex(int getAlternateIndex, int setAlternateIndex)
    {
        var index = list.BinarySearch(getAlternateIndex);
        if (index < 0)
        {
            return false;
        }

        list[index].AlternateIndex = setAlternateIndex;
        list.Sort(); // needs sort to keep order
        return true;
    }

    public bool TryReplaceByValue(T searchValue, T replaceValue, out int replacedIndex)
    {
        replacedIndex = IndexOfValue(searchValue);
        if (replacedIndex != -1)
        {
            list[replacedIndex].Value = replaceValue;
            return true;
        }
        return false;
    }

    public void Clear()
    {
        list.Clear();
    }

    public void Clear(IEnumerable<(int OrderedAlternateIndex, T Value)> values)
    {
        list.Clear();
        list.AddRange(values.Select(x => new IndexedValue(x.OrderedAlternateIndex, x.Value)));
    }

    public IEnumerator<T> GetEnumerator()
    {
        foreach (var item in list)
        {
            yield return item.Value;
        }
    }

    IEnumerator IEnumerable.GetEnumerator()
    {
        return GetEnumerator();
    }

    public IEnumerable<(int AlternateIndex, T Value)> GetIndexedValues()
    {
        foreach (var item in list)
        {
            yield return (item.AlternateIndex, item.Value);
        }
    }

    int IndexOfValue(T value)
    {
        var span = list.AsSpan();
        for (int i = 0; i < span.Length; i++)
        {
            if (EqualityComparer<T>.Default.Equals(span[i].Value, value))
            {
                return i;
            }
        }
        return -1;
    }

    // Assigns consecutive alternate indexes to the values while they are inserted.
    // RefList normally disposes it in foreach, but can reject the index before enumeration.
    class InsertIterator(int startingIndex, IEnumerable<T> values) : IEnumerable<IndexedValue>, IEnumerator<IndexedValue>
    {
        readonly IEnumerator<T> iter = values.GetEnumerator();
        bool disposed;
        IndexedValue current;

        public int ConsumedCount { get; private set; }

        public IndexedValue Current => current;

        object IEnumerator.Current => Current;

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            iter.Dispose();
        }

        public bool MoveNext()
        {
            if (iter.MoveNext())
            {
                current = new(startingIndex + ConsumedCount, iter.Current);
                ConsumedCount++;
                return true;
            }
            return false;
        }

        public void Reset() { }

        public IEnumerator<IndexedValue> GetEnumerator() => this;

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    struct IndexedValue : IComparable<IndexedValue>
    {
        public int AlternateIndex; // mutable
        public T Value; // mutable

        public IndexedValue(int alternateIndex, T value)
        {
            this.AlternateIndex = alternateIndex;
            this.Value = value;
        }

        public static implicit operator IndexedValue(int alternateIndex) // for query
        {
            return new IndexedValue(alternateIndex, default!);
        }

        public int CompareTo(IndexedValue other)
        {
            return AlternateIndex.CompareTo(other.AlternateIndex);
        }

        public override string ToString()
        {
            return (AlternateIndex, Value).ToString();
        }
    }
}
