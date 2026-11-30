namespace GroupLib.Models
{
    internal sealed class CountNode
    {
        private readonly Dictionary<object, CountNode> byKey = [];
        private CountNode? nullChild;

        public object? Key { get; }
        public int Count { get; set; }
        public List<CountNode> Children { get; } = [];

        public CountNode(object? key) => Key = key;

        public CountNode GetOrAdd(object? key)
        {
            if (key is null)
            {
                if (nullChild is not null) return nullChild;

                nullChild = new CountNode(null);

                Children.Add(nullChild);

                return nullChild;
            }

            if (byKey.TryGetValue(key, out CountNode? existing)) return existing;

            CountNode created = new(key);

            byKey.Add(key, created);
            Children.Add(created);

            return created;
        }
    }
}
