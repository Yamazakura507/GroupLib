using GroupLib.Models;

namespace GroupLib.Services;

/// <summary>
/// Creates stable, hierarchical group trees without modifying the source sequence.
/// </summary>
public static class GroupEngine
{
    /// <summary>
    /// Groups a sequence using one or more grouping rules.
    /// Explicit LevelIndex values are ordered ascending; unindexed rules follow in declaration order.
    /// Group keys retain their first-occurrence order in the source sequence, and item order
    /// inside each leaf is preserved. Null grouping keys are supported.
    /// </summary>
    /// <typeparam name="TItem">The item type.</typeparam>
    /// <typeparam name="TParameter">Enum identifying groupable item properties.</typeparam>
    /// <param name="source">Items to group, normally already sorted by the consumer.</param>
    /// <param name="rules">Grouping rules. Explicit indices are processed ascending; unindexed rules follow in declaration order.</param>
    /// <param name="keySelector">Returns the value represented by a rule for an item.</param>
    /// <param name="cancellationToken">Cancels the grouping calculation when a newer request supersedes it.</param>
    /// <returns>Root nodes for the first grouping level, or an empty result when no rules are supplied.</returns>
    /// <exception cref="ArgumentNullException">The source or key selector is null.</exception>
    /// <exception cref="ArgumentException">A grouping parameter is repeated.</exception>
    public static IReadOnlyList<GroupNode<TItem, TParameter>> Group<TItem, TParameter>(
        this IEnumerable<TItem> source,
        IEnumerable<GroupRule<TParameter>>? rules,
        Func<TItem, TParameter, object?> keySelector,
        CancellationToken cancellationToken = default)
        where TParameter : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keySelector);

        GroupRule<TParameter>[] orderedRules = NormalizeRules(rules, nameof(rules));

        if (orderedRules.Length == 0) return Array.Empty<GroupNode<TItem, TParameter>>();

        return source.ToList().Build(orderedRules, keySelector, 0, cancellationToken);
    }

    /// <summary>
    /// Builds only the visible page hierarchy while retaining complete group counts from the full hierarchy.
    /// </summary>
    /// <param name="visibleSource">The currently visible page or scroll batch.</param>
    /// <param name="completeGroups">The complete hierarchy calculated for the filtered source.</param>
    /// <param name="rules">The grouping rules.</param>
    /// <param name="keySelector">Extracts the grouping key for an item.</param>
    /// <param name="cancellationToken">Cancels projection when the view changes.</param>
    /// <exception cref="ArgumentException">A grouping parameter is repeated.</exception>
    public static IReadOnlyList<GroupNode<TItem, TParameter>> GroupVisible<TItem, TParameter>(
        this IEnumerable<TItem> visibleSource,
        IReadOnlyList<GroupNode<TItem, TParameter>> completeGroups,
        IEnumerable<GroupRule<TParameter>>? rules,
        Func<TItem, TParameter, object?> keySelector,
        CancellationToken cancellationToken = default)
        where TParameter : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(visibleSource);
        ArgumentNullException.ThrowIfNull(completeGroups);
        ArgumentNullException.ThrowIfNull(keySelector);

        GroupRule<TParameter>[] ordered = NormalizeRules(rules, nameof(rules));

        return ordered.Length == 0
            ? Array.Empty<GroupNode<TItem, TParameter>>()
            : BuildVisible(visibleSource.ToList(), completeGroups, ordered, keySelector, 0, cancellationToken);
    }

    private static IReadOnlyList<GroupNode<TItem, TParameter>> BuildVisible<TItem, TParameter>(
        IReadOnlyList<TItem> items,
        IReadOnlyList<GroupNode<TItem, TParameter>> fullNodes,
        IReadOnlyList<GroupRule<TParameter>> rules,
        Func<TItem, TParameter, object?> keySelector,
        int level,
        CancellationToken cancellationToken)
        where TParameter : struct, Enum
    {
        TParameter parameter = rules[level].GroupParametr;
        List<GroupBucket<TItem>> buckets = [];
        Dictionary<object, GroupBucket<TItem>> byKey = [];
        GroupBucket<TItem>? nullBucket = null;
        Dictionary<object, GroupNode<TItem, TParameter>> fullNodesByKey = [];
        GroupNode<TItem, TParameter>? fullNullNode = null;

        foreach (GroupNode<TItem, TParameter> fullNode in fullNodes)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (fullNode.Value is null) fullNullNode ??= fullNode;
            else fullNodesByKey.TryAdd(fullNode.Value, fullNode);
        }

        foreach (TItem item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            object? key = keySelector(item, parameter);
            GroupBucket<TItem>? bucket;

            if (key is null)
            {
                bucket = nullBucket;

                if (bucket is null)
                {
                    bucket = new GroupBucket<TItem>(null);
                    nullBucket = bucket;

                    buckets.Add(bucket);
                }
            }
            else if (!byKey.TryGetValue(key, out bucket))
            {
                bucket = new GroupBucket<TItem>(key);

                byKey.Add(key, bucket);
                buckets.Add(bucket);
            }

            bucket.Items.Add(item);
        }

        List<GroupNode<TItem, TParameter>> result = new(buckets.Count);

        foreach (GroupBucket<TItem> bucket in buckets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            GroupNode<TItem, TParameter>? full = bucket.Key is null ? fullNullNode : fullNodesByKey.GetValueOrDefault(bucket.Key);

            if (level == rules.Count - 1)
                result.Add(new GroupNode<TItem, TParameter>(
                    parameter, 
                    bucket.Key, 
                    items: bucket.Items,
                    totalItemCount: full?.TotalItemCount ?? bucket.Items.Count));
            else
                result.Add(new GroupNode<TItem, TParameter>(
                    parameter, 
                    bucket.Key,
                    children: BuildVisible(
                        bucket.Items,
                        full?.Children ?? Array.Empty<GroupNode<TItem, TParameter>>(),
                        rules, 
                        keySelector, 
                        level + 1, 
                        cancellationToken),
                    totalItemCount: full?.TotalItemCount ?? bucket.Items.Count));
        }

        return result;
    }

    /// <summary>
    /// Builds a count-only group hierarchy. Unlike <see cref="Group{TItem, TParameter}(IEnumerable{TItem}, IEnumerable{GroupRule{TParameter}}, Func{TItem, TParameter, object?}, CancellationToken)"/>,
    /// this method does not retain item references in each leaf group and is intended for large list controls.
    /// </summary>
    /// <param name="source">The full filtered sequence.</param>
    /// <param name="rules">The grouping rules.</param>
    /// <param name="keySelector">Returns a key for an item and grouping parameter.</param>
    /// <param name="cancellationToken">Cancels the count calculation.</param>
    /// <returns>A hierarchy containing group counts but no item references.</returns>
    public static IReadOnlyList<GroupNode<TItem, TParameter>> GroupCounts<TItem, TParameter>(
        this IEnumerable<TItem> source,
        IEnumerable<GroupRule<TParameter>>? rules,
        Func<TItem, TParameter, object?> keySelector,
        CancellationToken cancellationToken = default)
        where TParameter : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(keySelector);

        GroupRule<TParameter>[] ordered = NormalizeRules(rules, nameof(rules));

        if (ordered.Length == 0) return Array.Empty<GroupNode<TItem, TParameter>>();

        CountNode root = new(null);
        int scanned = 0;

        foreach (TItem item in source)
        {
            if ((++scanned & 0x3FF) == 0) cancellationToken.ThrowIfCancellationRequested();

            CountNode parent = root;

            for (int level = 0; level < ordered.Length; level++)
            {
                object? key = keySelector(item, ordered[level].GroupParametr);
                parent = parent.GetOrAdd(key);
                parent.Count++;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        return FreezeCountNodes<TItem, TParameter>(root.Children, ordered, 0);
    }

    private static GroupRule<TParameter>[] NormalizeRules<TParameter>(
        IEnumerable<GroupRule<TParameter>>? rules,
        string parameterName)
        where TParameter : struct, Enum
    {
        GroupRule<TParameter>[] configured = rules?.ToArray() ?? [];
        HashSet<TParameter> usedParameters = [];

        foreach (GroupRule<TParameter> rule in configured)
        {
            ArgumentNullException.ThrowIfNull(rule, parameterName);

            if (!usedParameters.Add(rule.GroupParametr))
                throw new ArgumentException($"Grouping parameter '{rule.GroupParametr}' cannot be repeated.", parameterName);
        }

        return configured
            .Select((rule, index) => new { Rule = rule, Index = index })
            .OrderBy(item => item.Rule.LevelIndex.HasValue ? 0 : 1)
            .ThenBy(item => item.Rule.LevelIndex)
            .ThenBy(item => item.Index)
            .Select(item => item.Rule)
            .ToArray();
    }

    private static IReadOnlyList<GroupNode<TItem, TParameter>> FreezeCountNodes<TItem, TParameter>(
        IReadOnlyList<CountNode> nodes,
        IReadOnlyList<GroupRule<TParameter>> rules,
        int level)
        where TParameter : struct, Enum
    {
        TParameter parameter = rules[level].GroupParametr;
        List<GroupNode<TItem, TParameter>> result = new(nodes.Count);

        foreach (CountNode node in nodes)
        {
            IReadOnlyList<GroupNode<TItem, TParameter>> children = level == rules.Count - 1
                ? Array.Empty<GroupNode<TItem, TParameter>>()
                : FreezeCountNodes<TItem, TParameter>(node.Children, rules, level + 1);

            result.Add(new GroupNode<TItem, TParameter>(parameter, node.Key, children: children, totalItemCount: node.Count));
        }

        return result;
    }

    /// <summary>
    /// Groups a sequence using enum parameters without creating rule objects.
    /// </summary>
    /// <typeparam name="TItem">The item type.</typeparam>
    /// <typeparam name="TParameter">The enum identifying groupable properties.</typeparam>
    /// <param name="source">Items to group.</param>
    /// <param name="parameters">Grouping parameters in declaration order.</param>
    /// <param name="keySelector">Returns the key for an item and parameter.</param>
    /// <returns>The resulting grouping hierarchy.</returns>
    public static IReadOnlyList<GroupNode<TItem, TParameter>> Group<TItem, TParameter>(
        this IEnumerable<TItem> source,
        IEnumerable<TParameter> parameters,
        Func<TItem, TParameter, object?> keySelector)
        where TParameter : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(parameters);

        return source.Group(parameters.Select(parameter => new GroupRule<TParameter>(parameter)), keySelector);
    }

    private static IReadOnlyList<GroupNode<TItem, TParameter>> Build<TItem, TParameter>(
        this IReadOnlyList<TItem> items,
        IReadOnlyList<GroupRule<TParameter>> rules,
        Func<TItem, TParameter, object?> keySelector,
        int level,
        CancellationToken cancellationToken)
        where TParameter : struct, Enum
    {
        TParameter parameter = rules[level].GroupParametr;
        List<GroupBucket<TItem>> buckets = [];
        Dictionary<object, GroupBucket<TItem>> bucketsByKey = [];
        GroupBucket<TItem>? nullBucket = null;

        foreach (TItem item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            object? key = keySelector(item, parameter);
            GroupBucket<TItem>? bucket;

            if (key is null)
            {
                bucket = nullBucket;

                if (bucket is null)
                {
                    bucket = new GroupBucket<TItem>(null);
                    nullBucket = bucket;

                    buckets.Add(bucket);
                }
            }
            else if (!bucketsByKey.TryGetValue(key, out bucket))
            {
                bucket = new GroupBucket<TItem>(key);

                bucketsByKey.Add(key, bucket);
                buckets.Add(bucket);
            }

            bucket.Items.Add(item);
        }

        return buckets.Select(bucket => level == rules.Count - 1
                ? new GroupNode<TItem, TParameter>(parameter, bucket.Key, items: bucket.Items, totalItemCount: bucket.Items.Count)
                : new GroupNode<TItem, TParameter>(
                    parameter, 
                    bucket.Key,
                    children: bucket.Items.Build(rules, keySelector, level + 1, cancellationToken),
                    totalItemCount: bucket.Items.Count))
            .ToList();
    }
}