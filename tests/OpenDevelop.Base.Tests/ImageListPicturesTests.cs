using System.Buffers.Binary;
using System.Resources;
using System.Resources.Extensions;

using ICSharpCode.Decompiler.Util;

using OpenDevelop.AssemblyProjects;

using Xunit;

namespace OpenDevelop.Base.Tests;

/// <summary>
/// Two image lists as Visual Studio wrote them on Windows, from forms of dotnet/project-system (32 bit) and dotnet/winforms (8 bit), both under the
/// MIT license.
/// </summary>
public class ImageListPicturesTests
{
    const string Streamer = "System.Windows.Forms.ImageListStreamer, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089";

    [Fact]
    public void Pictures32Bit_KeepTheirTransparency()
    {
        var list = ImageListPictures.Read(Sample("ImageStream32"))!;
        Assert.Equal((16, 16, 3), (list.Width, list.Height, list.Pixels.Count));
        Assert.Equal(195, list.Pixels.Sum(p => Alpha(p).Count(a => a == 0)));
        // The folder: nothing in the corner, yellow in the middle.
        Assert.Equal(0, list.Pixels[0][3]);
        var middle = list.Pixels[0].AsSpan((8 * 16 + 5) * 4, 4);
        Assert.True(middle[2] > 200 && middle[1] > 150 && middle[0] < 150 && middle[3] == 255, Convert.ToHexString(middle));
    }

    [Fact]
    public void Pictures8Bit_TakeTheTransparencyFromTheMask()
    {
        var record = Sample("ImageStream8");
        var list = ImageListPictures.Read(record)!;
        Assert.Equal((16, 16, 2), (list.Width, list.Height, list.Pixels.Count));
        Assert.All(list.Pixels, p => Assert.All(Alpha(p), a => Assert.Equal(255, a)));
        // A red and a blue letter on white.
        Assert.Contains(list.Pixels[0].Chunk(4), p => p[2] > 200 && p[1] < 100 && p[0] < 100);
        Assert.Contains(list.Pixels[1].Chunk(4), p => p[0] > 150 && p[1] < 100 && p[2] < 100);

        // The mask of this list is empty. It ends the data: 16 rows of 8 bytes, the lowest first; byte 2 belongs to the second picture.
        var data = Expand(record);
        data[^(16 * 8 - 2)] = 0xC0;
        list = ImageListPictures.Read(Record(record, data))!;
        Assert.All(Alpha(list.Pixels[0]), a => Assert.Equal(255, a));
        Assert.Equal([0, 0, 255, 255], Alpha(list.Pixels[1]).Skip(15 * 16).Take(4));
        Assert.Equal(2, Alpha(list.Pixels[1]).Count(a => a == 0));
    }

    [Theory]
    [InlineData("ImageStream32")]
    [InlineData("ImageStream8")]
    public void DamagedData_IsNoImageList(string name)
    {
        var record = Sample(name);
        Assert.All(Enumerable.Range(0, record.Length - 1), length => Assert.Null(ImageListPictures.Read(record[..length])));
        var random = new Random(1);
        for (var i = 0; i < 5000; i++)
        {
            var damaged = (byte[])record.Clone();
            damaged[random.Next(damaged.Length)] = (byte)random.Next(256);
            // Wrong colors are all right, an exception is not.
            ImageListPictures.Read(damaged);
        }
    }

    [Fact]
    public void ExaggeratedSizes_AreRefused()
    {
        var record = Sample("ImageStream8");
        // 600 kB that say they are 76 MB.
        byte[] bomb = [.. "MSFt"u8, .. Enumerable.Repeat((byte)255, 600_000)];
        Assert.Null(ImageListPictures.Read(Record(record, bomb)));

        // Offsets of the number of pictures, their width, and the width and height of the bitmap.
        foreach (var at in new[] { 4, 10, 12, 28 + 18, 28 + 22 })
        {
            var data = Expand(record);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), 0xFFFF);
            Assert.Null(ImageListPictures.Read(Record(record, data)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothFormatsOfResourcesFiles_HoldTheRecord(bool preserialized)
    {
        var file = new MemoryStream();
        var record = Sample("ImageStream32");
        if (preserialized)
        {
            using var writer = new PreserializedResourceWriter(file);
#pragma warning disable SYSLIB0011 // The writer only copies the bytes.
            writer.AddBinaryFormattedResource("list", record, Streamer);
#pragma warning restore SYSLIB0011
            writer.Generate();
            file = new MemoryStream(file.ToArray());
        }
        else
        {
            using var writer = new ResourceWriter(file);
            writer.AddResourceData("list", Streamer, record);
            writer.Generate();
            file = new MemoryStream(file.ToArray());
        }
        var entry = Assert.IsType<ResourceSerializedObject>(Assert.Single(new ResourcesFile(file)).Value);
        Assert.Equal(3, ImageListPictures.Read(entry.GetBytes())!.Pixels.Count);
    }

    static byte[] Sample(string name)
    {
        using var reader = new StreamReader(typeof(ImageListPicturesTests).Assembly.GetManifestResourceStream($"OpenDevelop.Base.Tests.Resources.{name}.txt")!);
        return Convert.FromBase64String(reader.ReadToEnd());
    }

    static IEnumerable<byte> Alpha(byte[] pixels) => pixels.Chunk(4).Select(p => p[3]);

    static byte[] Expand(byte[] record)
    {
        var data = record.AsSpan(record.AsSpan().IndexOf("MSFt"u8) + 4)[..^1].ToArray();
        return [.. data.Chunk(2).SelectMany(pair => Enumerable.Repeat(pair[1], pair[0]))];
    }

    /// <summary>The record with other data. Before the data are its length and its type, a byte; behind it is the end mark.</summary>
    static byte[] Record(byte[] record, byte[] data)
    {
        byte[] result = [.. record.AsSpan(0, record.AsSpan().IndexOf("MSFt"u8)), .. data, record[^1]];
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(result.Length - 1 - data.Length - 5), data.Length);
        return result;
    }
}
