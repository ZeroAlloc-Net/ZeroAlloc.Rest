namespace ZeroAlloc.Rest.Generator;

// The source of the private header map every generated client carries. HttpError.Headers is an
// IReadOnlyDictionary, so any implementation of it keeps the shipped type; this one is built from
// one flat array, where a Dictionary of lists costs a dictionary, a list and a read-only wrapper
// for every header. It lives in the generated code because the runtime library cannot expose a
// type to it without new public API.
internal static class HeaderMapSource
{
    internal const string Text = """
    private sealed class __HeaderMap : global::System.Collections.Generic.IReadOnlyDictionary<string, global::System.Collections.Generic.IReadOnlyList<string>>
    {
        internal struct Entry
        {
            public string Key;
            public string[] Values;
            public global::System.Collections.Generic.IReadOnlyList<string>? View;
        }

        private readonly Entry[] _entries;
        private readonly int _count;

        internal __HeaderMap(Entry[] entries)
            : this(entries, entries.Length)
        {
        }

        private __HeaderMap(Entry[] entries, int count)
        {
            _entries = entries;
            _count = count;
        }

        // Response headers first, then content headers, as one dictionary would hold them: a name
        // in both, ignoring case, keeps its first spelling and takes the later values. Returns null
        // when there are no headers.
        internal static __HeaderMap? Copy(global::System.Net.Http.Headers.HttpHeaders response, global::System.Net.Http.Headers.HttpHeaders content)
        {
            var capacity = response.NonValidated.Count + content.NonValidated.Count;
            if (capacity == 0)
                return null;
            var entries = new Entry[capacity];
            var count = 0;
            Add(response, ref entries, ref count);
            Add(content, ref entries, ref count);
            return new __HeaderMap(entries, count);
        }

        private static void Add(global::System.Net.Http.Headers.HttpHeaders headers, ref Entry[] entries, ref int count)
        {
            foreach (var header in headers)
            {
                // The enumeration returns a fresh array of the parsed values for every header.
                var values = header.Value as string[] ?? new global::System.Collections.Generic.List<string>(header.Value).ToArray();
                var index = IndexOf(entries, count, header.Key);
                if (index >= 0)
                {
                    entries[index].Values = values;
                    entries[index].View = null;
                    continue;
                }
                if (count == entries.Length)
                    global::System.Array.Resize(ref entries, count + 1);
                entries[count].Key = header.Key;
                entries[count].Values = values;
                count++;
            }
        }

        private static int IndexOf(Entry[] entries, int count, string key)
        {
            for (var i = 0; i < count; i++)
                if (string.Equals(entries[i].Key, key, global::System.StringComparison.OrdinalIgnoreCase))
                    return i;
            return -1;
        }

        public int Count => _count;

        public global::System.Collections.Generic.IReadOnlyList<string> this[string key]
            => TryGetValue(key, out var value) ? value : throw new global::System.Collections.Generic.KeyNotFoundException($"The given key '{key}' was not present in the dictionary.");

        public global::System.Collections.Generic.IEnumerable<string> Keys
        {
            get
            {
                for (var i = 0; i < _count; i++)
                    yield return _entries[i].Key;
            }
        }

        public global::System.Collections.Generic.IEnumerable<global::System.Collections.Generic.IReadOnlyList<string>> Values
        {
            get
            {
                for (var i = 0; i < _count; i++)
                    yield return View(i);
            }
        }

        public bool ContainsKey(string key)
        {
            global::System.ArgumentNullException.ThrowIfNull(key);
            return IndexOf(_entries, _count, key) >= 0;
        }

        public bool TryGetValue(string key, [global::System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out global::System.Collections.Generic.IReadOnlyList<string> value)
        {
            global::System.ArgumentNullException.ThrowIfNull(key);
            var index = IndexOf(_entries, _count, key);
            if (index < 0)
            {
                value = null;
                return false;
            }
            value = View(index);
            return true;
        }

        public global::System.Collections.Generic.IEnumerator<global::System.Collections.Generic.KeyValuePair<string, global::System.Collections.Generic.IReadOnlyList<string>>> GetEnumerator()
        {
            for (var i = 0; i < _count; i++)
                yield return new global::System.Collections.Generic.KeyValuePair<string, global::System.Collections.Generic.IReadOnlyList<string>>(_entries[i].Key, View(i));
        }

        global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();

        // The list is made on first read and kept, so the same list comes back every time.
        private global::System.Collections.Generic.IReadOnlyList<string> View(int index)
            => _entries[index].View ??= new global::System.Collections.ObjectModel.ReadOnlyCollection<string>(_entries[index].Values);
    }
""";
}
