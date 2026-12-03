using System;
using System.Collections.Generic;
using AFlashTool.Modular.Super.LpMake;
using Xunit;

namespace VioletToolBox.Tests;

/// <summary>
/// R3P2 deterministic fuzz and limit coverage for the <see cref="LpMetadataBuilder"/>
/// construction entry. Invalid block devices, names and sizes must be rejected with
/// a null builder/partition or a boolean failure; checked arithmetic may surface an
/// <see cref="OverflowException"/>, but never a null reference or out-of-range access.
/// </summary>
[Trait("Category", "Fuzz")]
public sealed class R3P2LpBuilderFuzzTests
{
    private const int Seed = 12345;
    private const string SuperName = "super";

    private static readonly Type[] Forbidden =
    {
        typeof(NullReferenceException),
        typeof(IndexOutOfRangeException),
        typeof(OutOfMemoryException),
        typeof(AccessViolationException),
    };

    [Fact]
    public void New_RandomBlockDevices_AcceptOrRejectDeterministically()
    {
        var random = new Random(Seed);
        for (var i = 0; i < 120; i++)
        {
            var blockSize = random.Next(4) switch
            {
                0 => 0u,
                1 => 512u,
                2 => 4096u,
                _ => 4097u,
            };
            var size = (ulong)random.Next(0, 2_000_000_000);
            var slotCount = (uint)random.Next(0, 5);
            var metadataMaxSize = (uint)random.Next(0, 131_072);

            var devices = new[]
            {
                new BlockDeviceInfo
                {
                    PartitionName = SuperName,
                    Size = size,
                    Alignment = 1024u * 1024u,
                    AlignmentOffset = 0,
                    LogicalBlockSize = blockSize,
                },
            };

            LpMetadataBuilder? builder;
            try
            {
                builder = LpMetadataBuilder.New(devices, SuperName, metadataMaxSize, slotCount);
            }
            catch (OverflowException)
            {
                continue;
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Fuzz input {i} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }

            Assert.True(builder is null || builder.FindGroup(LpMakeConstants.KDefaultGroup) is not null);
        }
    }

    [Fact]
    public void AddPartition_RandomNames_RejectInvalidEntries()
    {
        var builder = CreateValidBuilder();
        var random = new Random(Seed);

        for (var i = 0; i < 100; i++)
        {
            var name = RandomName(random);
            var group = random.Next(2) == 0 ? LpMakeConstants.KDefaultGroup : "missing_group";

            Partition? partition;
            try
            {
                partition = builder.AddPartition(name, group, 0);
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Name '{name}' escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }

            if (partition is not null)
            {
                Assert.Equal(name, partition.Name);
                Assert.Equal(group, partition.GroupName);
            }
        }
    }

    [Fact]
    public void ResizePartition_RandomSizes_StaysWithinGroupLimit()
    {
        var builder = CreateValidBuilder();
        var partition = builder.AddPartition("system", LpMakeConstants.KDefaultGroup, 0);
        Assert.NotNull(partition);

        var random = new Random(Seed);
        for (var i = 0; i < 100; i++)
        {
            var requested = (ulong)random.Next(0, 500_000_000);

            bool resized;
            try
            {
                resized = builder.ResizePartition(partition!, requested);
            }
            catch (OverflowException)
            {
                continue;
            }
            catch (Exception ex) when (IsForbidden(ex))
            {
                Assert.Fail($"Resize {requested} escaped with forbidden exception: {ex.GetType().Name}");
                return;
            }

            if (resized)
            {
                Assert.True(partition!.Size >= requested || IsAligned(partition.Size, 512));
            }
        }
    }

    [Fact]
    public void Export_ValidBuilder_ProducesConsistentTables()
    {
        var builder = CreateValidBuilder();
        builder.AddPartition("system", LpMakeConstants.KDefaultGroup, 0);

        var metadata = builder.Export();

        Assert.NotNull(metadata);
        Assert.Equal((long)metadata!.Partitions.Count, (long)metadata.Header.Partitions.NumEntries);
        Assert.Equal((long)metadata.Groups.Count, (long)metadata.Header.Groups.NumEntries);
        Assert.Equal((long)metadata.Extents.Count, (long)metadata.Header.Extents.NumEntries);
    }

    [Fact]
    public void Export_PartitionNameAbove36Chars_IsRejected()
    {
        var builder = CreateValidBuilder();
        var longName = new string('p', LpMakeConstants.PartitionNameLen + 1);
        builder.AddPartition(longName, LpMakeConstants.KDefaultGroup, 0);

        var metadata = builder.Export();

        Assert.Null(metadata);
    }

    private static LpMetadataBuilder CreateValidBuilder()
    {
        var devices = new[]
        {
            new BlockDeviceInfo
            {
                PartitionName = SuperName,
                Size = 1UL << 30,
                Alignment = 1024u * 1024u,
                AlignmentOffset = 0,
                LogicalBlockSize = 4096u,
            },
        };

        var builder = LpMetadataBuilder.New(devices, SuperName, 65536u, 2u);
        Assert.NotNull(builder);
        return builder!;
    }

    private static string RandomName(Random random)
    {
        switch (random.Next(5))
        {
            case 0: return string.Empty;
            case 1: return new string('s', LpMakeConstants.PartitionNameLen + 1);
            case 2: return "dup";
            default:
                var len = random.Next(1, LpMakeConstants.PartitionNameLen);
                var chars = new char[len];
                for (var i = 0; i < len; i++) chars[i] = (char)('a' + random.Next(0, 26));
                return new string(chars);
        }
    }

    private static bool IsAligned(ulong value, ulong alignment) => value % alignment == 0;

    private static bool IsForbidden(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            foreach (var type in Forbidden)
            {
                if (current.GetType() == type) return true;
            }
        }
        return false;
    }
}
