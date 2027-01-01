using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using VioletToolBox.Core.Firehose;
using Xunit;

namespace VioletToolBox.Tests.Firehose
{
    public sealed class OplusSignatureChainTests : IDisposable
    {
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "violet_chain_" + Guid.NewGuid().ToString("N"));

        public OplusSignatureChainTests() => Directory.CreateDirectory(_dir);

        private string WriteArtifact(string name, byte[] content)
        {
            var path = Path.Combine(_dir, name);
            File.WriteAllBytes(path, content);
            return path;
        }

        [Fact]
        public void MissingArtifactIsReportedWithoutLocalHash()
        {
            var artifact = OplusSignatureChain.InspectArtifact(Path.Combine(_dir, "absent.bin"));

            Assert.False(artifact.Exists);
            Assert.Equal(0, artifact.SizeBytes);
            Assert.Null(artifact.LocalSha256);
            Assert.False(string.IsNullOrWhiteSpace(artifact.Issue));
        }

        [Fact]
        public void ExistingArtifactRecordsSizeAndLocalSha256()
        {
            var content = System.Text.Encoding.UTF8.GetBytes("abc");
            var path = WriteArtifact("digest.bin", content);

            var artifact = OplusSignatureChain.InspectArtifact(path);

            Assert.True(artifact.Exists);
            Assert.Equal(content.Length, artifact.SizeBytes);
            Assert.True(string.IsNullOrEmpty(artifact.Issue));
            Assert.Equal(32, artifact.LocalSha256!.Length);

            var expected = SHA256.HashData(content);
            Assert.Equal(expected, artifact.LocalSha256);
        }

        [Fact]
        public void EmptyArtifactIsRejectedLocally()
        {
            var path = WriteArtifact("empty.bin", Array.Empty<byte>());

            var artifact = OplusSignatureChain.InspectArtifact(path);

            Assert.False(artifact.Exists);
            Assert.False(string.IsNullOrWhiteSpace(artifact.Issue));
        }

        [Fact]
        public void ReportSeparatesOfflineStagesFromDeviceDependentStages()
        {
            var digest = WriteArtifact("digest.bin", new byte[16]);
            var signature = WriteArtifact("sig.bin", new byte[256]);

            var report = OplusSignatureChain.Inspect(digest, signature);

            Assert.Equal(2, report.Artifacts.Count);
            Assert.True(report.AllArtifactsPresent);
            Assert.Equal(5, report.Stages.Count);

            var offline = report.Stages.First(s => !s.RequiresDevice);
            Assert.False(offline.RequiresDevice);
            Assert.True(offline.OfflineVerified);

            var deviceStages = report.Stages.Where(s => s.RequiresDevice).ToList();
            Assert.Equal(4, deviceStages.Count);
            Assert.All(deviceStages, s =>
            {
                Assert.True(s.RequiresDevice);
                Assert.False(s.OfflineVerified);
            });
        }

        [Fact]
        public void MissingArtifactMarksOfflineStageUnverified()
        {
            var report = OplusSignatureChain.Inspect(null, null);

            Assert.False(report.AllArtifactsPresent);
            Assert.All(report.Stages.Where(s => !s.RequiresDevice),
                s => Assert.False(s.OfflineVerified));
        }

        [Fact]
        public void ParseSignatureNodesMapsAttributes()
        {
            var xml = "<data><sig TargetName=\"sig\" size_in_bytes=\"256\" verbose=\"1\" /></data>";

            var nodes = OplusSignatureChain.ParseSignatureNodes(xml);

            Assert.Single(nodes);
            var node = nodes[0];
            Assert.Equal("sig", node.TargetName);
            Assert.Equal(256, node.SizeBytes);
            Assert.True(node.Verbose);
        }

        [Fact]
        public void ParseSignatureNodesIgnoresGarbageAndEmptyInput()
        {
            Assert.Empty(OplusSignatureChain.ParseSignatureNodes(string.Empty));
            Assert.Empty(OplusSignatureChain.ParseSignatureNodes("<not xml"));
            Assert.Empty(OplusSignatureChain.ParseSignatureNodes("<data><program label=\"x\" /></data>"));
        }

        public void Dispose() => Directory.Delete(_dir, true);
    }
}
