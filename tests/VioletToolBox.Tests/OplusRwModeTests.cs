using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class OplusRwModeTests
    {
        [Theory]
        [InlineData(OplusRwMode.GptBackup)]
        [InlineData(OplusRwMode.GptMain)]
        public void KnownModesAreRecognized(string mode)
        {
            Assert.True(OplusRwMode.IsKnown(mode));
            Assert.True(OplusRwMode.TryParse(mode, out var normalized));
            Assert.Equal(mode, normalized);
        }

        [Theory]
        [InlineData("oplus_gptbackup")]
        [InlineData("oplus_gptmain")]
        public void NormalizeLowercasesKnownMode(string mode)
        {
            Assert.Equal(mode, OplusRwMode.Normalize(mode.ToUpperInvariant()));
        }

        [Fact]
        public void UnknownModeFailsParseAndIsPreservedByNormalize()
        {
            Assert.False(OplusRwMode.IsKnown("some_unknown_mode"));
            Assert.False(OplusRwMode.TryParse("some_unknown_mode", out _));
            Assert.Equal("some_unknown_mode", OplusRwMode.Normalize("some_unknown_mode"));
        }

        [Fact]
        public void EmptyModeIsParsedAsEmptyAndIsNotKnown()
        {
            Assert.False(OplusRwMode.IsKnown(string.Empty));
            Assert.True(OplusRwMode.TryParse(null, out var normalized));
            Assert.Equal(string.Empty, normalized);
            Assert.Equal(string.Empty, OplusRwMode.Normalize("   "));
        }
    }
}
