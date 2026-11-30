using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Mavericks.UserLayering.Tests
{
    public sealed class LayeringStateTests
    {
        private const string Json = @"{
            ""schemaVersion"": 1,
            ""tiers"": [""starter"", ""standard"", ""advanced"", ""expert""],
            ""nodes"": [{""endLevel"": 3, ""ruleSet"": ""first""}],
            ""loop"": {""enabled"": true, ""interval"": 2, ""count"": 4, ""ruleSet"": ""transitions""},
            ""ruleSets"": {
                ""first"": {""mode"": ""initial"", ""fallback"": ""standard"", ""groups"": {""any"": [{
                    ""priority"": 1, ""target"": ""advanced"", ""match"": ""all"", ""conditions"": [
                        {""metric"": ""undo_count"", ""aggregation"": ""sum"", ""operator"": ""eq"", ""value"": 0}
                    ]
                }]}},
                ""transitions"": {""mode"": ""transition"", ""maxStep"": 1, ""groups"": {""advanced"": [{
                    ""priority"": 1, ""target"": ""expert"", ""match"": ""all"", ""conditions"": [
                        {""metric"": ""perfect_pass"", ""aggregation"": ""ratio_if"",
                         ""filter"": {""operator"": ""eq"", ""value"": true}, ""operator"": ""gte"", ""value"": 100}
                    ]
                }]}}
            }
        }";

        private static LevelSample Sample(int level, bool perfect = true) => new LevelSample(level,
            new Dictionary<string, double> { ["undo_count"] = 0, ["perfect_pass"] = perfect ? 1 : 0 });

        [Test]
        public void ProductCanChooseFourTiersAndEvaluateFirstAtLevelThree()
        {
            var policy = LevelLayeringPolicy.Parse(Json);
            var state = new LayeringState("starter");
            Assert.AreEqual(3, policy.FirstEndLevel);
            Assert.IsTrue(state.Record(Sample(1), policy));
            Assert.IsTrue(state.Record(Sample(2), policy));
            Assert.AreEqual("starter", state.Tier);
            Assert.IsTrue(state.Record(Sample(3), policy));
            Assert.AreEqual("advanced", state.Tier);
            Assert.IsFalse(state.Record(Sample(3), policy));
            Assert.IsTrue(state.Record(Sample(4), policy));
            Assert.IsTrue(state.Record(Sample(5), policy));
            Assert.AreEqual("expert", state.Tier);
            Assert.AreEqual(5, state.LastEvaluated);
        }

        [Test]
        public void PolicyCanArriveLateAndRetainMetricsAcrossRestarts()
        {
            var state = new LayeringState("starter");
            for (int level = 1; level <= 4; level++)
                state.Record(Sample(level));
            string saved = state.ExportSnapshot();

            state = LayeringState.RestoreSnapshot(saved);
            var policy = LevelLayeringPolicy.Parse(Json);
            Assert.IsTrue(state.EvaluateThrough(policy, 4));
            Assert.AreEqual("advanced", state.Tier);
            saved = state.ExportSnapshot();

            state = LayeringState.RestoreSnapshot(saved);
            Assert.AreEqual(3, state.LastEvaluated);
            state.Record(Sample(5), policy);
            Assert.AreEqual("expert", state.Tier);
        }

        [Test]
        public void MissingMetricIsNotTreatedAsZero()
        {
            var policy = LevelLayeringPolicy.Parse(Json);
            var state = new LayeringState("starter");
            state.Record(Sample(1), policy);
            state.Record(new LevelSample(2, new Dictionary<string, double>()), policy);
            state.Record(Sample(3), policy);
            Assert.AreEqual("standard", state.Tier);
        }

        [Test]
        public void DuplicateAndOutOfOrderReportsCannotBackfillAMissedStage()
        {
            var state = new LayeringState("starter");
            var policy = LevelLayeringPolicy.Parse(Json);
            Assert.IsTrue(state.Record(Sample(1), policy));
            Assert.IsFalse(state.Record(Sample(1, perfect: false), policy));
            Assert.IsTrue(state.Record(Sample(3), policy));
            Assert.IsFalse(state.Record(Sample(2), policy));
            Assert.AreEqual("standard", state.Tier);
            Assert.AreEqual(3, state.LastEvaluated);
        }

        [Test]
        public void GappedWindowKeepsTierButNextCompleteWindowCanPromote()
        {
            var state = new LayeringState("starter");
            var policy = LevelLayeringPolicy.Parse(Json);
            for (int level = 1; level <= 3; level++)
                state.Record(Sample(level), policy);
            state.Record(Sample(5), policy);
            Assert.AreEqual("advanced", state.Tier);
            Assert.AreEqual(5, state.LastEvaluated);

            state.Record(Sample(6), policy);
            state.Record(Sample(7), policy);
            Assert.AreEqual("expert", state.Tier);
            Assert.AreEqual(7, state.LastEvaluated);
        }

        [TestCase(double.NaN)]
        [TestCase(double.PositiveInfinity)]
        [TestCase(double.NegativeInfinity)]
        public void NonFiniteMetricsUseFallback(double invalidMetric)
        {
            var state = new LayeringState("starter");
            var policy = LevelLayeringPolicy.Parse(Json);
            state.Record(Sample(1), policy);
            state.Record(new LevelSample(2, new Dictionary<string, double> { ["undo_count"] = invalidMetric }), policy);
            state.Record(Sample(3), policy);
            Assert.AreEqual("standard", state.Tier);
        }

        [Test]
        public void FiniteCycleStopsAtTheLastConfiguredWindowEvenAtMaximumLevel()
        {
            var state = new LayeringState("starter");
            var policy = LevelLayeringPolicy.Parse(Json);
            for (int level = 1; level <= 11; level++)
                state.Record(Sample(level, perfect: false), policy);
            Assert.AreEqual(11, state.LastEvaluated);
            Assert.IsFalse(state.EvaluateThrough(policy, int.MaxValue));
            Assert.AreEqual(11, state.LastEvaluated);
        }

        [Test]
        public void UnboundedCycleFindsLastWindowAtMaximumLevelWithoutOverflow()
        {
            var state = new LayeringState("starter");
            var policy = LevelLayeringPolicy.Parse(Json.Replace("\"count\": 4", "\"count\": null"));
            Assert.IsTrue(state.EvaluateThrough(policy, int.MaxValue));
            Assert.AreEqual(int.MaxValue, state.LastEvaluated);
            Assert.IsFalse(state.EvaluateThrough(policy, int.MaxValue));
            Assert.AreEqual("standard", state.Tier);
        }

        [Test]
        public void ProductCanRestrictPolicyTransitionDistance()
        {
            string skip = Json.Replace("\"maxStep\": 1", "\"maxStep\": 2")
                .Replace("\"advanced\": [{", "\"standard\": [{");
            Assert.DoesNotThrow(() => LevelLayeringPolicy.Parse(skip));
            Assert.Throws<FormatException>(() => LevelLayeringPolicy.Parse(skip, maximumTransitionStep: 1));
        }
    }
}
