using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine.Scripting;

namespace Mavericks.UserLayering
{
    /// <summary>一个分层上下文的进度。产品决定上下文数量、策略来源、写存档的时机和存储介质。</summary>
    [Preserve]
    public sealed class LayeringState
    {
        [JsonProperty, Preserve] private List<LevelSample> _samples = new List<LevelSample>();

        [JsonProperty, Preserve] public string Tier { get; private set; }
        [JsonProperty, Preserve] public int LastEvaluated { get; private set; }

        [JsonConstructor, Preserve]
        private LayeringState()
        {
        }

        public LayeringState(string initialTier, int lastEvaluated = 0, IEnumerable<LevelSample> history = null)
        {
            if (string.IsNullOrWhiteSpace(initialTier))
                throw new ArgumentException("需要指定初始档位。", nameof(initialTier));
            if (lastEvaluated < 0)
                throw new ArgumentOutOfRangeException(nameof(lastEvaluated));

            Tier = initialTier;
            LastEvaluated = lastEvaluated;
            if (history == null)
                return;
            foreach (LevelSample sample in history)
                TryAppend(sample);
        }

        /// <summary>记录已通关样本，忽略重复或倒退的关号。暂时没有策略时也可以积累近期样本。</summary>
        public bool Record(LevelSample sample, LevelLayeringPolicy policy = null, int minimumRetained = 200)
        {
            if (!TryAppend(sample))
                return false;

            int keep = Math.Max(Math.Max(1, minimumRetained), policy?.LongestWindow ?? 0);
            int discard = _samples.Count - keep;
            if (discard > 0)
                _samples.RemoveRange(0, discard);

            if (policy != null)
                EvaluateThrough(policy, sample.Level, minimumRetained);
            return true;
        }

        private bool TryAppend(LevelSample sample)
        {
            if (sample == null || sample.Level <= 0)
                return false;
            _samples ??= new List<LevelSample>();
            if (_samples.Count > 0 && sample.Level <= _samples[_samples.Count - 1].Level)
                return false;
            _samples.Add(sample);
            return true;
        }

        /// <summary>
        /// 作用：推进已到达的评估节点，支持策略晚于游玩记录载入。
        /// 关键流程：首次评估使用策略的兜底规则。之后缺少完整窗口数据时保持原档，跳过已超出保留范围的旧窗口。
        /// </summary>
        public bool EvaluateThrough(LevelLayeringPolicy policy, int completedLevel, int minimumRetained = 200)
        {
            if (policy == null || completedLevel < policy.FirstEndLevel)
                return false;

            _samples ??= new List<LevelSample>();
            int previous = LastEvaluated;
            if (LastEvaluated < policy.FirstEndLevel &&
                policy.TryGetNextWindow(0, completedLevel, out int firstStart, out int firstEnd, out string firstSet))
                SubmitWindow(policy, firstStart, firstEnd, firstSet);

            int recent = Math.Max(Math.Max(1, minimumRetained), _samples.Count);
            int cursor = Math.Max(LastEvaluated, completedLevel - recent);
            while (policy.TryGetNextWindow(cursor, completedLevel, out int start, out int end, out string set))
            {
                SubmitWindow(policy, start, end, set);
                cursor = end;
            }
            return previous != LastEvaluated;
        }

        private void SubmitWindow(LevelLayeringPolicy policy, int start, int end, string ruleSet)
        {
            Tier = policy.Evaluate(ruleSet, start, end, Tier, _samples);
            LastEvaluated = end;
        }

        public string ExportSnapshot() => JsonConvert.SerializeObject(this);

        /// <summary>只读统计指定窗口内的指标。没有有效指标的样本不计入 measured。</summary>
        public int CountMetricMatches(int start, int end, string metric, double expected, out int measured)
        {
            measured = 0;
            int matches = 0;
            if (_samples == null)
                return 0;

            foreach (var sample in _samples)
            {
                if (sample == null || sample.Level < start || sample.Level > end ||
                    !sample.TryGetMetric(metric, out double value) || double.IsNaN(value) || double.IsInfinity(value))
                    continue;

                measured++;
                if (value == expected)
                    matches++;
            }
            return matches;
        }

        public static LayeringState RestoreSnapshot(string json)
        {
            var state = JsonConvert.DeserializeObject<LayeringState>(json);
            if (state == null || string.IsNullOrWhiteSpace(state.Tier) || state.LastEvaluated < 0 ||
                state._samples == null)
                throw new FormatException("分层存档格式无效。");
            return state;
        }
    }
}
