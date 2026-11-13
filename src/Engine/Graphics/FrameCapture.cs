using Silk.NET.OpenGL;

namespace Engine.Graphics;

/// <summary>Снимок готового кадра из OpenGL в BMP без доступа к рабочему столу.</summary>
public static class FrameCapture
{
    public static unsafe void SaveBmp(GL gl, int width, int height, string path)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Размер кадра должен быть положительным.");

        // BMP хранит строки снизу вверх и пиксели BGRA — тот же порядок запрашиваем у OpenGL.
        var pixels = new byte[checked(width * height * 4)];
        gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        gl.ReadBuffer(ReadBufferMode.Back);
        fixed (byte* data = pixels)
            gl.ReadPixels(0, 0, (uint)width, (uint)height, PixelFormat.Bgra, PixelType.UnsignedByte, data);

        using var file = File.Create(path);
        using var writer = new BinaryWriter(file);
        WriteBmp(writer, width, height, pixels);
    }

    internal static void WriteBmp(BinaryWriter writer, int width, int height, byte[] pixels)
    {
        var size = checked(width * height * 4);
        if (width <= 0 || height <= 0 || pixels.Length != size)
            throw new ArgumentException("Размер массива пикселей не совпадает с размером кадра.", nameof(pixels));

        writer.Write((ushort)0x4D42); // BM
        writer.Write(checked(54 + size));
        writer.Write(0);
        writer.Write(54);
        writer.Write(40);
        writer.Write(width);
        writer.Write(height);
        writer.Write((ushort)1);
        writer.Write((ushort)32);
        writer.Write(0);
        writer.Write(size);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(0);
        writer.Write(pixels);
    }
}
