using System;
using Xunit;

namespace RoomFinishNumerator.Tests
{
    public class FinishScopeTests
    {
        [Theory]
        [InlineData("{\"ids\":[1],\"options\":{\"openings\":\"delete\"}}")]
        [InlineData("{\"ids\":[1],\"options\":{\"phaseFilterId\":4}}")]
        public void RejectsInvalidOpeningModes(string json)
        {
            Assert.Throws<ArgumentException>(() => FinishScope.Parse(json, "openings", "phaseFilterId"));
        }

        [Fact]
        public void AcceptsExplicitOpeningCalculationAndPhaseFilter()
        {
            var request = FinishScope.Parse("{\"ids\":[1],\"options\":{\"openings\":\"calculate\",\"phaseFilterId\":123}}",
                "openings", "phaseFilterId");
            Assert.Single(request.Ids);
            Assert.Equal("calculate", request.Openings);
            Assert.Equal(123L, request.PhaseFilterId);
        }

        [Theory]
        [InlineData("{\"ids\":[]}")]
        [InlineData("{\"ids\":[1,1]}")]
        [InlineData("{\"ids\":[1],\"options\":{\"byLevel\":\"false\"}}")]
        [InlineData("{\"ids\":[1],\"options\":{\"unknown\":true}}")]
        [InlineData("{\"ids\":[1],\"ids\":[2]}")]
        public void RejectsRequestsThatWouldChangeTheScope(string json)
        {
            Assert.Throws<ArgumentException>(() => FinishScope.Parse(json, "byLevel"));
        }

        [Fact]
        public void PreservesWideIdsAndSortsTheScope()
        {
            var scope = FinishScope.Parse("{\"ids\":[4294967296,3],\"options\":{\"byLevel\":true}}", "byLevel");
            Assert.Equal(new long[] { 3, 4294967296 }, scope.Ids);
            Assert.True(scope.Flag("byLevel"));
        }
    }
}
