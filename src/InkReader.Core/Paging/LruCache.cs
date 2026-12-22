namespace InkReader.Core.Paging;

/// <summary>简单 LRU 缓存（用于章节页缓存等场景）。</summary>
public sealed class LruCache<K, V> where K : notnull
{
    private readonly LinkedList<(K Key, V Value)> _list = new();
    private readonly Dictionary<K, LinkedListNode<(K Key, V Value)>> _map = new();
    private readonly int _capacity;

    public LruCache(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }

    public int Count => _map.Count;
    public int Capacity => _capacity;

    public bool TryGet(K key, out V value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            _list.Remove(node);
            _list.AddFirst(node);
            value = node.Value.Value;
            return true;
        }
        value = default!;
        return false;
    }

    public void Add(K key, V value)
    {
        if (_map.TryGetValue(key, out var node))
        {
            node.Value = (key, value);
            _list.Remove(node);
            _list.AddFirst(node);
            return;
        }
        var newNode = _list.AddFirst((key, value));
        _map[key] = newNode;
        if (_map.Count > _capacity)
        {
            var last = _list.Last!;
            _list.RemoveLast();
            _map.Remove(last.Value.Key);
        }
    }

    /// <summary>移除一个键（例如某章规则变化后使它的分页失效）。</summary>
    public bool Remove(K key)
    {
        if (!_map.TryGetValue(key, out var node)) return false;
        _list.Remove(node);
        _map.Remove(key);
        return true;
    }

    public void Clear()
    {
        _list.Clear();
        _map.Clear();
    }
}
