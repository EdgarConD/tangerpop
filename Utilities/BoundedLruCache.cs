namespace ChineseView.Utilities;

// Callers synchronize access when a cache is shared between threads.
internal sealed class BoundedLruCache<TKey, TValue> where TKey : notnull
{
    private readonly int _capacity;
    private readonly Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>> _entries;
    private readonly LinkedList<(TKey Key, TValue Value)> _recency = new();

    public BoundedLruCache(int capacity, IEqualityComparer<TKey>? comparer = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacity);
        _capacity = capacity;
        _entries = new Dictionary<TKey, LinkedListNode<(TKey Key, TValue Value)>>(comparer);
    }

    public bool TryGetValue(TKey key, out TValue value)
    {
        if (!_entries.TryGetValue(key, out var node))
        {
            value = default!;
            return false;
        }

        _recency.Remove(node);
        _recency.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    public void Set(TKey key, TValue value)
    {
        if (_entries.TryGetValue(key, out var existing))
        {
            existing.Value = (key, value);
            _recency.Remove(existing);
            _recency.AddFirst(existing);
            return;
        }

        var node = _recency.AddFirst((key, value));
        _entries.Add(key, node);
        if (_entries.Count > _capacity)
        {
            var oldest = _recency.Last!;
            _entries.Remove(oldest.Value.Key);
            _recency.RemoveLast();
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _recency.Clear();
    }
}
