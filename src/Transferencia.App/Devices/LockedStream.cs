using System.IO;

namespace Transferencia.App.Devices;

/// <summary>
/// Lectura de un archivo del teléfono que comparte un candado con el resto de las llamadas
/// al dispositivo. Windows (WPD/MTP) no admite bien llamadas simultáneas al mismo teléfono:
/// así, una copia, las miniaturas y la búsqueda se turnan en vez de pisarse.
/// </summary>
public sealed class LockedStream(Stream inner, object gate) : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count)
    {
        lock (gate) return inner.Read(buffer, offset, count);
    }

    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) lock (gate) inner.Dispose();
        base.Dispose(disposing);
    }
}
