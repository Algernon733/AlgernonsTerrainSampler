using AlgernonsTerrainSampler.Supported.Watersheds;
using Watersheds.WorldGen.WatershedGenerationPipeline.MainStreamValidationStages.Large;
using Watersheds.WorldGen.WatershedGenerationPipeline.MainStreamValidationStages.Small;

namespace AlgernonsTerrainSampler.Tests
{
    public class WatershedsStreamLoopsTests : IDisposable
    {
        public void Dispose()
        {
            WatershedsStreamLoops.Remove();
            GC.SuppressFinalize(this);
        }

        [Fact]
        public void Two_streams_through_one_chunk_go_round_without_it()
            => Assert.Throws<StageStub.RoundForEverException>(() => new SmallMainStreamValidationStage().Settle());

        [Fact]
        public void The_stronger_gets_its_turn_and_the_one_that_waited_goes_on()
        {
            Assert.True(WatershedsStreamLoops.Install(typeof(WatershedsStreamLoopsTests).Assembly));

            Assert.Equal(["strong", "weak"], new SmallMainStreamValidationStage().Settle());
            Assert.Equal(["strong", "weak"], new LargeMainStreamValidationStage().Settle());
        }

        [Fact]
        public void An_exception_leaves_no_stream_waiting()
        {
            Assert.True(WatershedsStreamLoops.Install(typeof(WatershedsStreamLoopsTests).Assembly));
            SmallMainStreamValidationStage stage = new() { Fails = true };

            _ = Assert.Throws<InvalidOperationException>(() => stage.Settle());
            stage.Fails = false;
            Assert.Equal(["strong", "weak"], stage.Settle());
        }

        [Fact]
        public void A_version_without_these_stages_is_said_to_be_unknown()
            => Assert.False(WatershedsStreamLoops.Install(typeof(string).Assembly));
    }

    /// <summary>What the stages do that matters here: a stream that meets a stronger one has all of the chunk settled first, itself among them.</summary>
    public abstract class StageStub
    {
        public sealed class RoundForEverException : Exception;

        private readonly string[] chunk = ["weak", "strong"];
        private int rounds;

        protected List<string> Settled { get; } = [];

        public bool Fails { get; set; }

        public IReadOnlyList<string> Settle()
        {
            _ = this.Validate("weak");
            return this.Settled;
        }

        protected abstract bool Validate(string stream);

        protected void SettleChunk(string stream)
        {
            if (++this.rounds > 100)
                throw new RoundForEverException();

            if (stream == "weak")
            {
                foreach (string other in this.chunk)
                    _ = this.Validate(other);
            }

            if (this.Fails)
                throw new InvalidOperationException();

            this.Settled.Add(stream);
        }
    }
}

namespace Watersheds.WorldGen.WatershedGenerationPipeline.MainStreamValidationStages.Small
{
    public class SmallMainStreamValidationStage : AlgernonsTerrainSampler.Tests.StageStub
    {
        protected override bool Validate(string stream) => this.ValidateMainStream(stream);

        public bool ValidateMainStream(string streamSystem) => this.Settled.Contains(streamSystem) || this.ResolveConflictsAndFinalize(streamSystem, null);

        private bool ResolveConflictsAndFinalize(string streamSystem, object? conflictingStreams)
        {
            this.SettleChunk(streamSystem);
            return conflictingStreams == null;
        }
    }
}

namespace Watersheds.WorldGen.WatershedGenerationPipeline.MainStreamValidationStages.Large
{
    public class LargeMainStreamValidationStage : AlgernonsTerrainSampler.Tests.StageStub
    {
        protected override bool Validate(string stream) => this.ValidateMainStream(stream);

        public bool ValidateMainStream(string streamSystem) => this.Settled.Contains(streamSystem) || this.ResolveConflictsAndFinalize(streamSystem, null);

        private bool ResolveConflictsAndFinalize(string streamSystem, object? conflictingStreams)
        {
            this.SettleChunk(streamSystem);
            return conflictingStreams == null;
        }
    }
}
