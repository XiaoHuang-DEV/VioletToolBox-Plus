using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WpfApp1.Ouga;
using Xunit;

namespace VioletToolBox.Tests;

public sealed class OfpSegmentedSuperMergerTests
{
    private static readonly byte[] SegmentPlaceholder = [1];
    private static readonly int[] ExpectedOrder = [0, 1, 2];

    [Theory]
    [InlineData("super.0.ab12cd.img", 0)]
    [InlineData("super1.img", 1)]
    [InlineData("super.img-2", 2)]
    [InlineData("super_3.bin", 3)]
    [InlineData("super.4.raw", 4)]
    public void ThreeNamingSchemesMatchSegmentIndex(string fileName, int expected)
    {
        Assert.True(OfpSegmentedSuperMerger.TryMatchSegmentIndex(fileName, out int index));
        Assert.Equal(expected, index);
    }

    [Theory]
    [InlineData("super.img")]
    [InlineData("super_meta.img")]
    [InlineData("boot.img")]
    public void NonSegmentNamesAreRejected(string fileName)
    {
        Assert.False(OfpSegmentedSuperMerger.TryMatchSegmentIndex(fileName, out _));
    }

    private static string MakeTempSegmentDir(params string[] names)
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ouga_seg_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        foreach (var name in names)
            File.WriteAllBytes(Path.Combine(dir, name), SegmentPlaceholder);
        return dir;
    }

    [Fact]
    public void ContiguousSegmentsAreSortedAscending()
    {
        var dir = MakeTempSegmentDir("super1.img", "super0.img", "super2.img");
        var result = OfpSegmentedSuperMerger.ValidateAndSortSegments(
            Directory.EnumerateFiles(dir));
        var indexes = result.Select(p => OfpSegmentedSuperMerger.TryMatchSegmentIndex(Path.GetFileName(p), out var i) ? i : -1).ToArray();
        Assert.Equal(ExpectedOrder, indexes);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void DuplicateSegmentIndexIsRejected()
    {
        var dir = MakeTempSegmentDir("super.0.a.img", "super0.img", "super1.img");
        Assert.Throws<InvalidDataException>(() =>
            OfpSegmentedSuperMerger.ValidateAndSortSegments(Directory.EnumerateFiles(dir)));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void GapInSegmentNumberingIsRejected()
    {
        var dir = MakeTempSegmentDir("super0.img", "super2.img");
        Assert.Throws<InvalidDataException>(() =>
            OfpSegmentedSuperMerger.ValidateAndSortSegments(Directory.EnumerateFiles(dir)));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void StartIndexOtherThanZeroOrOneIsRejected()
    {
        var dir = MakeTempSegmentDir("super2.img", "super3.img");
        Assert.Throws<InvalidDataException>(() =>
            OfpSegmentedSuperMerger.ValidateAndSortSegments(Directory.EnumerateFiles(dir)));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void SingleSegmentIsRejected()
    {
        var dir = MakeTempSegmentDir("super0.img");
        Assert.Throws<InvalidDataException>(() =>
            OfpSegmentedSuperMerger.ValidateAndSortSegments(Directory.EnumerateFiles(dir)));
        Directory.Delete(dir, true);
    }
}
