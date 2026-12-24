// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Analyzers.Tests;

public sealed class UnorderedEnumerationAnalyzerTests
{
    private const string Usings = """
        using System; using System.Collections; using System.Collections.Concurrent; using System.Collections.Frozen;
        using System.Collections.Generic; using System.Collections.Immutable; using System.Linq;

        """;

    private const string Mark = "[assembly: Nobara.Core.DeterministicGeneration]\n";

    private static void Verify(string body) =>
        AnalyzerVerifier.Verify(new UnorderedEnumerationAnalyzer(), Usings + Mark + "public static class Ores { " + body + " }");

    [Fact]
    public void Reports_loops_over_unordered_collections()
    {
        Verify("""
            public static void Of(
                Dictionary<string, int> map, HashSet<int> set, IReadOnlyDictionary<string, int> view, IReadOnlySet<int> setView, ConcurrentDictionary<int, int> shared,
                FrozenDictionary<string, int> frozen, FrozenSet<int> frozenSet, ImmutableHashSet<int> immutable, Hashtable table)
            {
                foreach (var pair in {|NOB704:map|}) { }
                foreach (string key in {|NOB704:map.Keys|}) { }
                foreach (int value in {|NOB704:map.Values|}) { }
                foreach (int x in {|NOB704:set|}) { }
                foreach (var pair in {|NOB704:view|}) { }
                foreach (string key in {|NOB704:view.Keys|}) { }
                foreach (int x in {|NOB704:setView|}) { }
                foreach (int x in {|NOB704:shared.Values|}) { }
                foreach (string key in {|NOB704:frozen.Keys|}) { }
                foreach (int x in {|NOB704:frozenSet.Items|}) { }
                foreach (int x in {|NOB704:immutable|}) { }
                foreach (DictionaryEntry entry in {|NOB704:table|}) { }
                foreach (int x in (IEnumerable<int>){|NOB704:set|}) { }
            }
            """);
    }

    [Fact]
    public void Reports_copies_queries_and_spread_elements()
    {
        Verify("""
            public static void Of(Dictionary<string, int> map, HashSet<int> set, int[] target)
            {
                set.CopyTo(target);
                var enumerator = set.GetEnumerator();
                List<string> keys = new({|NOB704:map.Keys|});
                int first = {|NOB704:set|}.First();
                int[] all = [.. {|NOB704:set|}];
                IEnumerable<int> values = {|NOB704:map.Values|};
            }
            """.Replace("set.CopyTo", "{|NOB704:set|}.CopyTo", StringComparison.Ordinal).Replace("set.GetEnumerator", "{|NOB704:set|}.GetEnumerator", StringComparison.Ordinal));
    }

    [Fact]
    public void Reports_keys_and_values_that_are_already_enumerable()
    {
        Verify("""
            public static void Of(IReadOnlyDictionary<string, int> view, IDictionary<string, int> map, FrozenDictionary<string, int> frozen, FrozenSet<int> set, List<string> list)
            {
                string first = {|NOB704:view.Keys|}.First();
                int sum = {|NOB704:view.Values|}.Select(x => x + 1).First();
                list.AddRange({|NOB704:view.Keys|});
                list = new List<string>({|NOB704:map.Keys|});
                var keys = {|NOB704:view.Keys|};
                first = {|NOB704:frozen.Keys|}[0] + {|NOB704:frozen.Keys|}.Select(x => x).First();
                var items = {|NOB704:set.Items|};
                int count = map.Keys.Count + frozen.Keys.Length + (map.Keys.Contains("tin") ? 1 : 0);
                foreach (string key in view.Keys.Order(StringComparer.Ordinal)) { }
                var known = new HashSet<string>(view.Keys);
            }
            """);
    }

    [Fact]
    public void Reports_wrappers_bags_and_methods_of_the_module_that_number_what_they_receive()
    {
        Verify("""
            public static void Of(System.Collections.ObjectModel.ReadOnlyDictionary<string, int> view, ConcurrentBag<int> bag, HashSet<string> set)
            {
                foreach (var pair in {|NOB704:view|}) { }
                foreach (string key in {|NOB704:view.Keys|}) { }
                {|NOB704:bag|}.TryTake(out int x);
                var ids = Number({|NOB704:set|});
            }

            public static Dictionary<string, int> Number(IEnumerable<string> names)
            {
                var ids = new Dictionary<string, int>();
                foreach (string name in names) ids[name] = ids.Count;
                return ids;
            }
            """);
    }

    [Fact]
    public void Reports_strings_sorted_by_the_culture()
    {
        Verify("""
            public static void Of(HashSet<string> set, Dictionary<string, int> map)
            {
                foreach (string x in {|NOB704:set|}.Order()) { }
                foreach (string x in new SortedSet<string>({|NOB704:set|})) { }
                foreach (string x in new SortedSet<string>(set, StringComparer.Ordinal)) { }
                foreach (var x in new SortedDictionary<string, int>(map, StringComparer.Ordinal)) { }
                foreach (string x in set.ToImmutableSortedSet(StringComparer.Ordinal)) { }
            }
            """);
    }

    [Fact]
    public void Accepts_sorted_elements_lookups_and_ordered_collections()
    {
        Verify("""
            public static int Of(Dictionary<string, int> map, HashSet<int> set, List<int> list, SortedDictionary<int, int> sorted, int[] array, FrozenDictionary<string, int> frozen)
            {
                int total = map["iron"] + map.Count + (set.Contains(3) ? 1 : 0) + (frozen.TryGetValue("tin", out int tin) ? tin : 0);
                foreach (string key in map.Keys.Order(StringComparer.Ordinal)) total += map[key];
                foreach (string key in frozen.Keys.Order(StringComparer.Ordinal)) total += frozen[key];
                foreach (int x in new SortedSet<int>(set)) total += x;
                foreach (int x in list) total += x;
                foreach (var pair in sorted) total += pair.Value;
                foreach (int x in array) total += x;
                return total;
            }
            """);
    }

    [Fact]
    public void Accepts_filling_a_collection_that_has_no_order_either()
    {
        Verify("""
            public static void Of(Dictionary<string, int> map, HashSet<int> set)
            {
                var copy = new HashSet<int>(set);
                copy.UnionWith(set);
                HashSet<int> spread = [.. set, 4];
                var frozen = map.ToFrozenDictionary();
                var other = new Dictionary<string, int>(map);
            }
            """);
    }

    [Fact]
    public void Ignores_assemblies_that_are_not_marked()
    {
        AnalyzerVerifier.Verify(new UnorderedEnumerationAnalyzer(), Usings + "public static class Ores { public static void Of(HashSet<int> set) { foreach (int x in set) { } } }");
    }
}
