// SPDX-License-Identifier: GPL-3.0-only

using System.Buffers.Binary;
using System.IO.Compression;
using System.Text.Json;
using OnslaughtRebuild.Host;
using OnslaughtRebuild.Parity.Flow;
using Xunit;

namespace OnslaughtRebuild.Parity.Tests.Flow;

public sealed class FilmLibraryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"film-library-tests-{Guid.NewGuid():N}");

    public FilmLibraryTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private string WriteArchive(string relativePath, int width, int height, int rateNum, int rateDen, params byte[][] frames)
    {
        string full = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var blobs = new List<byte[]>(frames.Length);
        foreach (byte[] frame in frames)
        {
            using var ms = new MemoryStream();
            using (var zlib = new ZLibStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            {
                zlib.Write(frame);
            }

            blobs.Add(ms.ToArray());
        }

        using FileStream file = File.Create(full);
        Span<byte> header = stackalloc byte[28];
        "BFA1"u8.CopyTo(header);
        BinaryPrimitives.WriteInt32LittleEndian(header[4..], width);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], height);
        BinaryPrimitives.WriteInt32LittleEndian(header[12..], frames.Length);
        BinaryPrimitives.WriteInt32LittleEndian(header[16..], rateNum);
        BinaryPrimitives.WriteInt32LittleEndian(header[20..], rateDen);
        BinaryPrimitives.WriteInt32LittleEndian(header[24..], 4);
        file.Write(header);

        long offset = 28L + (frames.Length * 12L);
        Span<byte> entry = stackalloc byte[12];
        foreach (byte[] blob in blobs)
        {
            BinaryPrimitives.WriteInt64LittleEndian(entry, offset);
            BinaryPrimitives.WriteInt32LittleEndian(entry[8..], blob.Length);
            file.Write(entry);
            offset += blob.Length;
        }

        foreach (byte[] blob in blobs)
        {
            file.Write(blob);
        }

        return full;
    }

    [Fact]
    public void SubdirectoryCutsceneLookupNormalizesBackslashAndSlashSeparators()
    {
        byte[] frame0 = [1, 2, 3, 0, 4, 5, 6, 0, 7, 8, 9, 0, 10, 11, 12, 0];
        byte[] frame1 = [20, 21, 22, 0, 23, 24, 25, 0, 26, 27, 28, 0, 29, 30, 31, 0];
        WriteArchive("cutscenes/01.bfa", 2, 2, 25, 1, frame0, frame1);
        string soundFile = Path.Combine(_root, "cutscenes", "01.ogg");
        File.WriteAllBytes(soundFile, "OggS"u8.ToArray());

        var manifest = new Dictionary<string, object>
        {
            ["cutscenes/01"] = new
            {
                frames = 2,
                width = 2,
                height = 2,
                rate_num = 25,
                rate_den = 1,
                archive = "cutscenes/01.bfa",
                sound = "cutscenes/01.ogg",
            },
        };
        File.WriteAllText(Path.Combine(_root, "films.json"), JsonSerializer.Serialize(manifest));

        var library = new FilmLibrary(_root);

        Assert.Equal(new FilmHeader(2, 25, 1), library.Probe(@"cutscenes\01"));
        Assert.Equal(new FilmHeader(2, 25, 1), library.Probe("cutscenes/01"));
        Assert.Equal(new FilmHeader(2, 25, 1), library.Probe(@"CUTSCENES\01"));
        Assert.Equal(@"cutscenes\01", FmvLookup.CutsceneName(1, library));
        Assert.Equal(@"cutscenes\02_small", FmvLookup.CutsceneName(2, library));
        Assert.Equal((2, 2), library.Size(@"cutscenes\01"));
        Assert.Equal(soundFile, library.SoundPath(@"cutscenes\01"));
        Assert.Equal(frame0, library.Frame(@"cutscenes\01", 0));
        Assert.Equal(frame1, library.Frame("cutscenes/01", 1));
    }

    [Fact]
    public void BackslashManifestKeysAndPathsAlsoResolveThroughPosixLookups()
    {
        byte[] frame0 = [9, 8, 7, 0];
        WriteArchive("cutscenes/03.bfa", 1, 1, 30, 1, frame0);
        var manifest = new Dictionary<string, object>
        {
            [@"cutscenes\03"] = new
            {
                frames = 1,
                width = 1,
                height = 1,
                rate_num = 30,
                rate_den = 1,
                archive = @"cutscenes\03.bfa",
                sound = (string?)null,
            },
        };
        File.WriteAllText(Path.Combine(_root, "films.json"), JsonSerializer.Serialize(manifest));

        var library = new FilmLibrary(_root);

        Assert.Equal(new FilmHeader(1, 30, 1), library.Probe("cutscenes/03"));
        Assert.Null(library.SoundPath("cutscenes/03"));
        Assert.Equal(frame0, library.Frame("cutscenes/03", 0));
    }

    [Fact]
    public void MissingFilmAndInvalidFrameOrHeaderAreRejected()
    {
        WriteArchive("LTLogo.bfa", 1, 1, 25, 1, [1, 2, 3, 0]);
        var manifest = new Dictionary<string, object>
        {
            ["LTLogo"] = new
            {
                frames = 1,
                width = 1,
                height = 1,
                rate_num = 25,
                rate_den = 1,
                archive = "LTLogo.bfa",
                sound = (string?)null,
            },
            ["Broken"] = new
            {
                frames = 1,
                width = 2,
                height = 2,
                rate_num = 25,
                rate_den = 1,
                archive = "LTLogo.bfa",
                sound = (string?)null,
            },
        };
        File.WriteAllText(Path.Combine(_root, "films.json"), JsonSerializer.Serialize(manifest));

        var library = new FilmLibrary(_root);

        Assert.Null(library.Probe(@"cutscenes\99"));
        Assert.Throws<KeyNotFoundException>(() => library.Size(@"cutscenes\99"));
        Assert.Throws<ArgumentOutOfRangeException>(() => library.Frame("LTLogo", 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => library.Frame("LTLogo", -1));
        Assert.Throws<InvalidDataException>(() => library.Frame("Broken", 0));
    }
}
