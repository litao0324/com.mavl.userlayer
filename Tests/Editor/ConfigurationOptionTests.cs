using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace Mavericks.UserLayering.Tests
{
    public class ConfigurationOptionTests
    {
        [Test]
        public void WebToolParity_AllValidComparatorAggregationAndFilterCombinationsMatch()
        {
            var asset = UnityEditor.AssetDatabase.LoadAssetAtPath<UnityEngine.TextAsset>(
                "Packages/com.mavericks.userlayering/Tests/Editor/Fixtures/WebToolComparisons.json");
            Assert.IsNotNull(asset, "测试夹具应通过 UPM 虚拟路径加载，兼容 Git、本地与嵌入包。");
            var fixture = JObject.Parse(asset.text);
            int checkedCases = 0;
            foreach (JObject item in (JArray)fixture["cases"])
            {
                var values = new List<double>();
                foreach (var v in (JArray)item["values"])
                    values.Add(v.Type == JTokenType.Boolean ? ((bool)v ? 1 : 0) : (double)v);
                Assert.AreEqual((bool)item["expected"], Pass((JObject)item["condition"], values.ToArray()),
                    "网页试算差异 case=" + checkedCases + ": " + item);
                checkedCases++;
            }
            Assert.AreEqual(924, checkedCases);
        }

        private static JObject Condition(string op, double lower, double? upper = null, string aggregation = "sum")
        {
            var c = new JObject { ["metric"] = "value", ["aggregation"] = aggregation, ["operator"] = op, ["value"] = lower };
            if (upper.HasValue) c["upperValue"] = upper.Value;
            return c;
        }

        private static JObject Policy(JArray conditions, int count = 1, string match = "all") => new JObject
        {
            ["schemaVersion"] = 1, ["tiers"] = new JArray("L", "M", "H"),
            ["nodes"] = new JArray(new JObject { ["endLevel"] = count, ["ruleSet"] = "first" }),
            ["ruleSets"] = new JObject { ["first"] = new JObject
            {
                ["mode"] = "initial", ["fallback"] = "L", ["groups"] = new JObject { ["any"] = new JArray(new JObject
                { ["priority"] = 1, ["target"] = "H", ["match"] = match, ["conditions"] = conditions }) }
            } }
        };

        private static List<LevelSample> Samples(params double[] values)
        {
            var samples = new List<LevelSample>();
            for (int i = 0; i < values.Length; i++) samples.Add(new LevelSample(i + 1,
                new Dictionary<string, double> { ["value"] = values[i] }));
            return samples;
        }

        private static bool Pass(JObject condition, params double[] values) =>
            LevelLayeringPolicy.Parse(Policy(new JArray(condition), values.Length).ToString())
                .Evaluate("first", 1, values.Length, "M", Samples(values)) == "H";

        [TestCase("lte", 2, true)][TestCase("lte", 3, true)][TestCase("lte", 4, false)]
        [TestCase("gte", 2, false)][TestCase("gte", 3, true)][TestCase("gte", 4, true)]
        [TestCase("lt", 2, true)][TestCase("lt", 3, false)][TestCase("lt", 4, false)]
        [TestCase("gt", 2, false)][TestCase("gt", 3, false)][TestCase("gt", 4, true)]
        [TestCase("eq", 2, false)][TestCase("eq", 3, true)][TestCase("eq", 4, false)]
        [TestCase("neq", 2, true)][TestCase("neq", 3, false)][TestCase("neq", 4, true)]
        public void ScalarComparators_PreserveEveryBoundary(string op, double value, bool expected)
        { Assert.AreEqual(expected, Pass(Condition(op, 3), value)); }

        [TestCase(-1, false)][TestCase(0, true)][TestCase(1, true)][TestCase(2, true)][TestCase(3, false)]
        public void Between_IsOneInclusiveCondition(double value, bool expected)
        { Assert.AreEqual(expected, Pass(Condition("between", 0, 2), value)); }

        [TestCase("sum", 6)][TestCase("avg", 1.5)][TestCase("min", 0)][TestCase("max", 3)]
        [TestCase("count_if", 2)][TestCase("ratio_if", 50)]
        public void AllSixAggregations_CanUseAnInclusiveResultInterval(string aggregation, double expected)
        {
            var c = Condition("between", expected, expected, aggregation);
            if (aggregation == "count_if" || aggregation == "ratio_if")
                c["filter"] = new JObject { ["operator"] = "between", ["value"] = 1, ["upperValue"] = 2 };
            Assert.IsTrue(Pass(c, 0, 1, 2, 3));
            c["value"] = expected + 0.1; c["upperValue"] = expected + 1;
            Assert.IsFalse(Pass(c, 0, 1, 2, 3));
        }

        [TestCase("lte", 2)][TestCase("gte", 3)][TestCase("lt", 1)][TestCase("gt", 2)]
        [TestCase("eq", 1)][TestCase("neq", 3)][TestCase("between", 2)]
        public void NumericSingleLevelFilters_SupportEveryComparator(string op, int expected)
        {
            var c = Condition("eq", expected, aggregation: "count_if");
            c["filter"] = new JObject { ["operator"] = op, ["value"] = 0, ["upperValue"] = 1 };
            Assert.IsTrue(Pass(c, -1, 0, 1, 2));
        }

        [TestCase(true, "eq")][TestCase(false, "eq")][TestCase(true, "neq")][TestCase(false, "neq")]
        public void BooleanSingleLevelFilters_AcceptYesNoWithEqualityAndInequality(bool expected, string op)
        {
            var c = Condition("eq", 50, aggregation: "ratio_if");
            c["filter"] = new JObject { ["operator"] = op, ["value"] = expected };
            Assert.IsTrue(Pass(c, 0, 1, 0, 1));
        }

        [TestCase("all", 2, false)][TestCase("any", 2, true)][TestCase("all", 3, true)]
        [TestCase("any", 1, false)][TestCase("all", 5, false)][TestCase("any", 5, true)]
        public void Between_RemainsAtomicInsideAndOrRules(string match, double value, bool expected)
        {
            var p = Policy(new JArray(Condition("between", 2, 4), Condition("gte", 3)), match: match);
            Assert.AreEqual(expected, LevelLayeringPolicy.Parse(p.ToString()).Evaluate("first", 1, 1, "M", Samples(value)) == "H");
        }

        [Test]
        public void NegativeAndFractionalBounds_AreInclusiveAndNotRounded()
        {
            Assert.IsTrue(Pass(Condition("between", -1.25, -0.5), -1.25));
            Assert.IsTrue(Pass(Condition("between", -1.25, -0.5), -0.5));
            Assert.IsFalse(Pass(Condition("between", -1.25, -0.5), -0.49));
            var c = Condition("between", 33.3, 33.4, "ratio_if");
            c["filter"] = new JObject { ["operator"] = "eq", ["value"] = true };
            Assert.IsTrue(Pass(c, 0, 1, 0), "占比以 0–100 表示，不是 0–1，也不取整。");
        }

        [TestCase("missing")][TestCase("null")][TestCase("reversed")][TestCase("nan")][TestCase("infinity")]
        public void InvalidIntervals_AreRejectedForResultAndFilter(string error)
        {
            foreach (bool filter in new[] { false, true })
            {
                var comparison = Condition("between", 1, 2);
                if (error == "missing") comparison.Remove("upperValue");
                if (error == "null") comparison["upperValue"] = JValue.CreateNull();
                if (error == "reversed") comparison["upperValue"] = 0;
                if (error == "nan") comparison["upperValue"] = double.NaN;
                if (error == "infinity") comparison["value"] = double.PositiveInfinity;
                var c = filter ? Condition("eq", 1, aggregation: "count_if") : comparison;
                if (filter) c["filter"] = comparison;
                Assert.Throws<FormatException>(() => LevelLayeringPolicy.Parse(Policy(new JArray(c)).ToString()),
                    "非法区间不能静默参与评估：" + error + ", filter=" + filter);
            }
        }

        [Test]
        public void PrioritiesAndMissingData_KeepTheirExistingMeaning()
        {
            var p = Policy(new JArray(Condition("between", 1, 3)));
            var rules = (JArray)p["ruleSets"]["first"]["groups"]["any"];
            var later = (JObject)rules[0].DeepClone(); later["priority"] = 2; later["target"] = "M"; rules.Insert(0, later);
            var policy = LevelLayeringPolicy.Parse(p.ToString());
            Assert.AreEqual("H", policy.Evaluate("first", 1, 1, "L", Samples(2)));
            Assert.AreEqual("L", policy.Evaluate("first", 1, 1, "M", new[] { new LevelSample(1, null) }));
        }

        [TestCase(null)][TestCase(2)]
        public void LoopOnlySchedule_UsesInitialTierAndFiniteOrContinuousWindows(int? count)
        {
            var p = Policy(new JArray(Condition("between", 0, 2)));
            p["nodes"] = new JArray();
            var set = (JObject)p["ruleSets"]["first"].DeepClone(); set["mode"] = "transition";
            set["groups"] = new JObject { ["M"] = set["groups"]["any"].DeepClone() };
            p["ruleSets"] = new JObject { ["next"] = set };
            p["loop"] = new JObject { ["enabled"] = true, ["interval"] = 2, ["count"] = count,
                ["initialTier"] = "M", ["ruleSet"] = "next" };
            var policy = LevelLayeringPolicy.Parse(p.ToString());
            Assert.AreEqual("M", policy.InitialTier); Assert.AreEqual(2, policy.FirstEndLevel);
            var state = new LayeringState(policy.InitialTier);
            for (int i = 1; i <= 6; i++) state.Record(new LevelSample(i, new Dictionary<string, double> { ["value"] = 1 }), policy);
            Assert.AreEqual("H", state.Tier);
            Assert.AreEqual(count.HasValue ? 4 : 6, state.LastEvaluated);
        }
    }
}
