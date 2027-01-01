namespace Overtone.Pilot.Core.Infrastructure;

/// <summary>Satır satır büyüyen günlük dosyaları.</summary>
public static class JsonLines
{
    /// <summary>Satırı ekler ve diske indirir. Uygulama önceki satırı yazarken kapandıysa yeni kayıt o yarım satıra yapışmaz.</summary>
    public static void Append(string path, ReadOnlySpan<byte> line)
    {
        using var f = new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        if (f.Length > 0)
        {
            f.Seek(-1, SeekOrigin.End);
            if (f.ReadByte() != '\n') f.WriteByte((byte)'\n');
        }
        f.Write(line);
        f.WriteByte((byte)'\n');
        f.Flush(true);
    }
}
