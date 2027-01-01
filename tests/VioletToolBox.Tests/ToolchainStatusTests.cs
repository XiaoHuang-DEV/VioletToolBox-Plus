using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using VioletToolBox.Core.Platform;
using Xunit;

namespace VioletToolBox.Tests
{
    /// <summary>
    /// Coverage for the bridge status snapshot: deterministic order, structured
    /// missing reasons, unsupported tool guidance, the user drop-in folder and
    /// stable JSON field names.
    /// </summary>
    public sealed class ToolchainStatusTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "vtb-status-" + Guid.NewGuid().ToString("N"));
        private readonly string _local;
        private readonly string _cache;

        public ToolchainStatusTests()
        {
            _local = Path.Combine(_root, "local");
            _cache = Path.Combine(_root, "cache");
            Directory.CreateDirectory(_root);
            Directory.CreateDirectory(_local);
            Directory.CreateDirectory(_cache);
        }

        public void Dispose()
        {
            try { Directory.Delete(_root, recursive: true); }
            catch (IOException) { }
        }

        [Fact]
        public void CatalogIsInRegisteredOrder()
        {
            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);

            Assert.Equal(ToolNames.All, statuses.Select(s => s.Name).ToArray());
        }

        [Fact]
        public void MissingToolCarriesReasonAndHint()
        {
            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);
            var adb = statuses.First(s => s.Name == ToolNames.Adb);

            Assert.False(adb.Available);
            Assert.Null(adb.ResolvedPath);
            Assert.False(string.IsNullOrWhiteSpace(adb.MissingReason));
            Assert.False(string.IsNullOrWhiteSpace(adb.Hint));
            Assert.Contains("adb", adb.MissingReason);
        }

        [Fact]
        public void PresentToolResolvesWithSource()
        {
            Directory.CreateDirectory(Path.Combine(_root, "platform-tools"));
            File.WriteAllText(Path.Combine(_root, "platform-tools", PlatformInfo.ToolFileName(ToolNames.Adb)), string.Empty);
            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);
            var adb = statuses.First(s => s.Name == ToolNames.Adb);

            Assert.True(adb.Available);
            Assert.Equal(Path.GetFullPath(Path.Combine(_root, "platform-tools", PlatformInfo.ToolFileName(ToolNames.Adb))), adb.ResolvedPath);
            Assert.Equal("platform-tools", adb.Source);
            Assert.Null(adb.MissingReason);
        }

        [Fact]
        public void MagiskbootReportsUnsupportedReason()
        {
            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);
            var magiskboot = statuses.First(s => s.Name == ToolNames.Magiskboot);

            Assert.False(magiskboot.Available);
            Assert.Contains("MacOS 产物", magiskboot.MissingReason);
            Assert.False(magiskboot.Provisionable);
        }

        [Fact]
        public void SerializationKeepsStableFieldNames()
        {
            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);
            var json = JsonSerializer.Serialize(statuses);

            Assert.Contains("\"Name\"", json);
            Assert.Contains("\"Available\"", json);
            Assert.Contains("\"ResolvedPath\"", json);
            Assert.Contains("\"Source\"", json);
            Assert.Contains("\"MissingReason\"", json);
            Assert.Contains("\"Hint\"", json);
            Assert.Contains("\"Provisionable\"", json);
        }

        [Fact]
        public void MissingHintNamesTheUserLocalDirectory()
        {
            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);
            var adb = statuses.First(s => s.Name == ToolNames.Adb);
            var kptools = statuses.First(s => s.Name == ToolNames.Kptools);
            var magiskboot = statuses.First(s => s.Name == ToolNames.Magiskboot);

            Assert.Contains(_local, adb.Hint);
            Assert.Contains(_local, kptools.Hint);
            Assert.Contains(_local, magiskboot.Hint);
            Assert.False(kptools.Provisionable);
        }

        [Fact]
        public void SelfBuiltBinaryInUserLocalDirectoryIsReportedWithSource()
        {
            File.WriteAllText(Path.Combine(_local, PlatformInfo.ToolFileName(ToolNames.Kptools)), string.Empty);

            var statuses = ToolStatusCatalog.Build(_root, _local, _cache);
            var kptools = statuses.First(s => s.Name == ToolNames.Kptools);

            Assert.True(kptools.Available);
            Assert.Equal(ToolResolver.UserToolSource, kptools.Source);
            Assert.Equal(Path.Combine(_local, PlatformInfo.ToolFileName(ToolNames.Kptools)), kptools.ResolvedPath);
            Assert.Null(kptools.MissingReason);
        }
    }
}
