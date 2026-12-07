using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine.Scripting;

namespace Mavericks.UserLayering
{
    /// <summary>网页导出的分层策略。这里只计算节点和档位，不访问关卡资源或存档。</summary>
    public sealed class LevelLayeringPolicy
    {
        [Preserve]
        private sealed class Configuration
        {
            [Preserve] public int SchemaVersion { get; set; }
            [Preserve] public string[] Tiers { get; set; }
            [Preserve] public Node[] Nodes { get; set; }
            [Preserve] public Cycle Loop { get; set; }
            [Preserve] public Dictionary<string, RuleSet> RuleSets { get; set; }
        }

        [Preserve]
        private sealed class Node
        {
            [Preserve] public int EndLevel { get; set; }
            [Preserve] public string RuleSet { get; set; }
        }

        [Preserve]
        private sealed class Cycle
        {
            [Preserve] public bool Enabled { get; set; }
            [Preserve] public int Interval { get; set; }
            [Preserve] public int? Count { get; set; }
            [Preserve] public string RuleSet { get; set; }
            [Preserve] public string InitialTier { get; set; }
        }

        [Preserve]
        private sealed class RuleSet
        {
            [Preserve] public string Mode { get; set; }
            [Preserve] public string Fallback { get; set; }
            [Preserve] public int? MaxStep { get; set; }
            [Preserve] public Dictionary<string, Rule[]> Groups { get; set; }
        }

        [Preserve]
        private sealed class Rule
        {
            [Preserve] public int Priority { get; set; }
            [Preserve] public string Target { get; set; }
            [Preserve] public string Match { get; set; }
            [Preserve] public Condition[] Conditions { get; set; }
        }

        [Preserve]
        private sealed class Condition
        {
            [Preserve] public string Metric { get; set; }
            [Preserve] public string Aggregation { get; set; }
            [Preserve] public string Operator { get; set; }
            [Preserve] public double? Value { get; set; }
            [Preserve] public double? UpperValue { get; set; }
            [Preserve] public Filter Filter { get; set; }
        }

        [Preserve]
        private sealed class Filter
        {
            [Preserve] public string Operator { get; set; }
            [Preserve] public JValue Value { get; set; }
            [Preserve] public JValue UpperValue { get; set; }

            public double Threshold => Value.Type == JTokenType.Boolean
                ? ((bool)Value ? 1d : 0d) : (double)Value;
            public double UpperThreshold => UpperValue.Type == JTokenType.Boolean
                ? ((bool)UpperValue ? 1d : 0d) : (double)UpperValue;
        }

        private readonly Configuration _config;

        public int FirstEndLevel => _config.Nodes.Length > 0 ? _config.Nodes[0].EndLevel : _config.Loop.Interval;
        public string InitialTier => _config.Nodes.Length == 0 ? _config.Loop.InitialTier : null;
        public int LongestWindow { get; }

        private LevelLayeringPolicy(Configuration config, int longestWindow)
        {
            _config = config;
            LongestWindow = longestWindow;
        }

        /// <summary>
        /// 作用：载入策略 JSON v1。档位从低到高排列，供升降档上限校验。
        /// 关键流程：产品可传入固定档位顺序与旧名映射；通用包不预设档名、首个节点关号或指标。
        /// </summary>
        public static LevelLayeringPolicy Parse(string json, IReadOnlyList<string> tierOrder = null,
            IReadOnlyDictionary<string, string> aliases = null, int? maximumTransitionStep = null)
        {
            Configuration config = JsonConvert.DeserializeObject<Configuration>(json);
            if (config == null || config.SchemaVersion != 1 || config.Nodes == null ||
                (config.Nodes.Length == 0 && config.Loop?.Enabled != true) ||
                config.RuleSets == null || maximumTransitionStep is < 0)
                throw new FormatException("策略必须为 schemaVersion 1，且包含有效的节点和规则集。");

            var tiers = BuildTierIndex(tierOrder ?? config.Tiers);
            var validated = new HashSet<string>(StringComparer.Ordinal);
            int previous = 0;
            int longestWindow = 0;
            foreach (Node node in config.Nodes)
            {
                if (node == null || node.EndLevel <= previous)
                    throw new FormatException("分层节点必须按关卡号递增。");
                ValidateRuleSet(config, node.RuleSet, previous == 0, tiers, aliases, maximumTransitionStep, validated);
                longestWindow = Math.Max(longestWindow, node.EndLevel - previous);
                previous = node.EndLevel;
            }

            Cycle cycle = config.Loop;
            if (cycle?.Enabled == true)
            {
                if (cycle.Interval <= 0 || cycle.Count is <= 0)
                    throw new FormatException("循环间隔和有限循环次数必须大于零。");
                ValidateRuleSet(config, cycle.RuleSet, false, tiers, aliases, maximumTransitionStep, validated);
                if (config.Nodes.Length == 0)
                {
                    cycle.InitialTier = NormalizeTier(cycle.InitialTier, aliases);
                    if (cycle.InitialTier == null || !tiers.ContainsKey(cycle.InitialTier))
                        throw new FormatException("仅循环策略需要有效的 loop.initialTier。");
                }
                longestWindow = Math.Max(longestWindow, cycle.Interval);
            }

            return new LevelLayeringPolicy(config, longestWindow);
        }

        private static Dictionary<string, int> BuildTierIndex(IReadOnlyList<string> order)
        {
            if (order == null || order.Count == 0)
                throw new FormatException("策略必须提供从低到高的档位列表。");
            var tiers = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < order.Count; i++)
            {
                string tier = order[i];
                if (string.IsNullOrWhiteSpace(tier) || tier == "any" || !tiers.TryAdd(tier, i))
                    throw new FormatException("档位标识必须非空且不重复，不能使用保留标识 any。");
            }
            return tiers;
        }

        private static string NormalizeTier(string tier, IReadOnlyDictionary<string, string> aliases) =>
            tier != null && aliases != null && aliases.TryGetValue(tier, out string canonical) ? canonical : tier;

        private static void ValidateRuleSet(Configuration config, string key, bool initial, Dictionary<string, int> tiers,
            IReadOnlyDictionary<string, string> aliases, int? maximumTransitionStep, HashSet<string> validated)
        {
            if (string.IsNullOrEmpty(key) || !config.RuleSets.TryGetValue(key, out RuleSet set) || set?.Groups == null ||
                set.Mode != (initial ? "initial" : "transition"))
                throw new FormatException("分层规则集缺失或模式错误。");
            if (!validated.Add(key))
                return;

            set.Fallback = NormalizeTier(set.Fallback, aliases);
            if (initial && (set.Fallback == null || !tiers.ContainsKey(set.Fallback)))
                throw new FormatException("首次分层需要有效的兜底档位。");

            int maxStep = set.MaxStep ?? 1;
            if (maximumTransitionStep.HasValue)
                maxStep = Math.Min(maxStep, maximumTransitionStep.Value);
            if (!initial && maxStep < 0)
                throw new FormatException("最大升降档步数不能为负。");

            var normalizedGroups = new Dictionary<string, Rule[]>(StringComparer.Ordinal);
            foreach (var group in set.Groups)
            {
                string groupKey = initial ? group.Key : NormalizeTier(group.Key, aliases);
                int current = 0;
                if (group.Value == null || groupKey == null || (initial ? groupKey != "any" : !tiers.TryGetValue(groupKey, out current)) ||
                    !normalizedGroups.TryAdd(groupKey, group.Value))
                    throw new FormatException("分层规则组无效或重复。");

                foreach (Rule rule in group.Value)
                {
                    if (rule == null)
                        throw new FormatException("分层规则不能为空。");
                    rule.Target = NormalizeTier(rule.Target, aliases);
                    if (rule.Target == null || !tiers.TryGetValue(rule.Target, out int target) ||
                        (!initial && Math.Abs(target - current) > maxStep) ||
                        (rule.Match != "all" && rule.Match != "any") || rule.Conditions == null || rule.Conditions.Length == 0)
                        throw new FormatException("分层规则无效，或超出策略允许的升降档步数。");

                    foreach (Condition condition in rule.Conditions)
                        ValidateCondition(condition);
                }
            }
            set.Groups = normalizedGroups;
        }

        private static void ValidateCondition(Condition condition)
        {
            if (condition == null || string.IsNullOrEmpty(condition.Metric) || !TryValidateOperator(condition.Operator) ||
                !condition.Value.HasValue || !IsFinite(condition.Value.Value))
                throw new FormatException("分层统计条件的指标、比较符或阈值无效。");
            ValidateInterval(condition.Operator, condition.Value.Value, condition.UpperValue);

            switch (condition.Aggregation)
            {
                case "sum":
                case "avg":
                case "min":
                case "max":
                    return;
                case "count_if":
                case "ratio_if":
                    Filter filter = condition.Filter;
                    if (!TryValidateOperator(filter?.Operator) || !IsNumericOrBoolean(filter.Value) || !IsFinite(filter.Threshold))
                        throw new FormatException("分层筛选条件的比较符或阈值无效。");
                    if (filter.Operator == "between")
                    {
                        if (!IsNumericOrBoolean(filter.UpperValue))
                            throw new FormatException("分层筛选区间必须提供有效的上限 upperValue。");
                        ValidateInterval(filter.Operator, filter.Threshold, filter.UpperThreshold);
                    }
                    return;
                default:
                    throw new FormatException("不支持的分层统计方式。");
            }
        }

        private static bool IsNumericOrBoolean(JValue value) => value != null &&
            (value.Type == JTokenType.Integer || value.Type == JTokenType.Float || value.Type == JTokenType.Boolean);

        private static void ValidateInterval(string op, double lower, double? upper)
        {
            if (op == "between" && (!upper.HasValue || !IsFinite(upper.Value) || upper.Value < lower))
                throw new FormatException("区间（含边界）需要有限的 upperValue，且上限不能小于下限 value。");
        }

        /// <summary>
        /// 作用：定位下一个已通关的评估窗口。
        /// 关键流程：先查指定节点，再按间隔直接定位循环，不逐关扫描；窗口始终从上一计划节点之后开始。
        /// </summary>
        public bool TryGetNextWindow(int afterLevel, int completedLevel, out int start, out int end, out string ruleSet)
        {
            start = 0;
            foreach (Node node in _config.Nodes)
            {
                if (node.EndLevel > afterLevel)
                {
                    end = node.EndLevel;
                    ruleSet = node.RuleSet;
                    ++start;
                    return end <= completedLevel;
                }
                start = node.EndLevel;
            }

            Cycle cycle = _config.Loop;
            if (cycle?.Enabled == true)
            {
                long index = ((long)afterLevel - start) / cycle.Interval + 1;
                long next = start + index * cycle.Interval;
                if ((!cycle.Count.HasValue || index <= cycle.Count.Value) && next <= completedLevel)
                {
                    end = (int)next;
                    start = end - cycle.Interval + 1;
                    ruleSet = cycle.RuleSet;
                    return true;
                }
            }

            end = 0;
            ruleSet = null;
            return false;
        }

        /// <summary>
        /// 作用：从当前分组的规则中取优先级最高的命中项。
        /// 关键流程：与网页试算一致，任一候选规则的数据不全则整轮兜底；只在通关节点运行。
        /// </summary>
        public string Evaluate(string key, int start, int end, string currentTier, IReadOnlyList<LevelSample> samples)
        {
            RuleSet set = _config.RuleSets[key];
            bool initial = set.Mode == "initial";
            string fallback = initial ? set.Fallback : currentTier;

            if (!set.Groups.TryGetValue(initial ? "any" : currentTier, out Rule[] rules))
                return fallback;

            if (end - start + 1 > samples.Count)
                return fallback;

            int index = samples.Count - 1;
            while (index >= 0 && samples[index].Level > end)
                --index;
            index -= end - start;
            if (index < 0)
                return fallback;
            for (int i = 0; i <= end - start; i++)
                if (samples[index + i].Level != start + i)
                    return fallback;

            Rule chosen = null;
            foreach (Rule rule in rules)
            {
                bool all = rule.Match == "all";
                bool matched = all;
                foreach (Condition condition in rule.Conditions)
                {
                    if (!TryEvaluateCondition(condition, samples, index, end - start + 1, out bool passes))
                        return fallback;
                    matched = all ? matched && passes : matched || passes;
                }
                if (matched && (chosen == null || chosen.Priority > rule.Priority))
                    chosen = rule;
            }

            return chosen?.Target ?? fallback;
        }

        private static bool TryEvaluateCondition(Condition condition, IReadOnlyList<LevelSample> samples, int index, int count,
            out bool passes)
        {
            double total = 0, min = double.PositiveInfinity, max = double.NegativeInfinity;
            bool filtered = condition.Aggregation == "count_if" || condition.Aggregation == "ratio_if";
            double threshold = filtered ? condition.Filter.Threshold : 0;
            double? upperThreshold = filtered && condition.Filter.Operator == "between"
                ? condition.Filter.UpperThreshold : (double?)null;
            int matching = 0;
            passes = false;
            for (int i = index; i < index + count; i++)
            {
                if (!samples[i].TryGetMetric(condition.Metric, out double n) || !IsFinite(n))
                    return false;
                total += n;
                min = Math.Min(min, n);
                max = Math.Max(max, n);
                if (filtered && Compare(n, condition.Filter.Operator, threshold, upperThreshold))
                    matching++;
            }

            double actual = condition.Aggregation switch
            {
                "sum" => total,
                "avg" => total / count,
                "min" => min,
                "max" => max,
                "count_if" => matching,
                _ => (double)matching / count * 100
            };
            passes = Compare(actual, condition.Operator, condition.Value.Value, condition.UpperValue);
            return true;
        }

        private static bool Compare(double actual, string op, double expected, double? upper = null) => op switch
        {
            "lte" => actual <= expected,
            "gte" => actual >= expected,
            "lt" => actual < expected,
            "gt" => actual > expected,
            "eq" => actual == expected,
            "neq" => actual != expected,
            "between" => upper.HasValue && actual >= expected && actual <= upper.Value,
            _ => false
        };

        private static bool TryValidateOperator(string op) =>
            op == "lte" || op == "gte" || op == "lt" || op == "gt" || op == "eq" || op == "neq" || op == "between";

        private static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
