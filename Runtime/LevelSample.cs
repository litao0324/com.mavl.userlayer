using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine.Scripting;

namespace Mavericks.UserLayering
{
    /// <summary>产品提交的一关样本，关号从 1 开始，指标按策略中的标识提供。</summary>
    [Preserve]
    public sealed class LevelSample
    {
        [JsonProperty, Preserve] private Dictionary<string, double> _metrics;

        [JsonProperty, Preserve] public int Level { get; private set; }

        [JsonConstructor, Preserve]
        private LevelSample()
        {
        }

        public LevelSample(int level, IReadOnlyDictionary<string, double> metrics)
        {
            if (level < 1)
                throw new ArgumentOutOfRangeException(nameof(level));

            Level = level;
            _metrics = new Dictionary<string, double>(StringComparer.Ordinal);
            if (metrics == null)
                return;

            foreach (var metric in metrics)
                _metrics.Add(metric.Key, metric.Value);
        }

        internal bool TryGetMetric(string key, out double value)
        {
            value = 0;
            return _metrics != null && _metrics.TryGetValue(key, out value);
        }
    }
}
