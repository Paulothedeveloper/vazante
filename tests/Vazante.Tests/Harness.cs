using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Vazante.Core;

static class Assert
{
    public static void True(bool condition, [CallerArgumentExpression(nameof(condition))] string? what = null)
    {
        if (!condition) throw new Exception("falso: " + what);
    }

    public static void Equal<T>(T expected, T actual, [CallerArgumentExpression(nameof(actual))] string? what = null)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new Exception($"{what}: esperado {expected}, veio {actual}");
    }

    public static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        catch (AggregateException e) when (e.InnerException is T) { return; }
        throw new Exception("esperava " + typeof(T).Name);
    }
}

/// <summary>Pasta temporaria propria de cada teste; "vol" faz o papel de raiz de volume.</summary>
sealed class Sandbox : IDisposable
{
    const string Prefix = "vazante-test-";

    public string Root { get; } = Path.Combine(Native.FinalPath(Path.GetTempPath()), Prefix + Guid.NewGuid().ToString("N"));
    public string Vol => Path.Combine(Root, "vol");
    public string Data => Path.Combine(Root, "data");
    public Env Env { get; }

    public Sandbox()
    {
        Directory.CreateDirectory(Vol);
        Env = new Env(Data, _ => Vol) { LockName = @"Local\" + Path.GetFileName(Root), Elevated = false };
    }

    public string Dir(string relative)
    {
        var path = Path.Combine(Vol, relative);
        Directory.CreateDirectory(path);
        return path;
    }

    public string File(string relative, string content = "conteudo")
    {
        var path = Path.Combine(Vol, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public FileEntry Entry(string path) => new(path, new FileInfo(path).Length, System.IO.File.GetLastWriteTimeUtc(path));

    /// <summary>Junction nao exige privilegio (link simbolico exigiria).</summary>
    public string Junction(string link, string target)
    {
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        p.WaitForExit();
        Assert.Equal(0, p.ExitCode);
        return link;
    }

    public string JournalText(string lote) => System.IO.File.ReadAllText(Journal.PathOf(Env, lote));

    public void WriteJournal(string lote, params Entry[] entries)
    {
        Directory.CreateDirectory(Env.JournalDir);
        var text = new StringBuilder();
        foreach (var e in entries) text.Append(JsonSerializer.Serialize(e, new JsonSerializerOptions(JsonSerializerDefaults.Web))).Append('\n');
        System.IO.File.WriteAllText(Journal.PathOf(Env, lote), text.ToString());
    }

    public void Dispose()
    {
        if (!Path.GetFileName(Root).StartsWith(Prefix)) throw new InvalidOperationException("recusando apagar " + Root);
        Delete(new DirectoryInfo(Root));
    }

    /// <summary>Junction e removido sem seguir o alvo.</summary>
    static void Delete(FileSystemInfo item)
    {
        if (item is DirectoryInfo d && (d.Attributes & FileAttributes.ReparsePoint) == 0)
            foreach (var child in d.GetFileSystemInfos()) Delete(child);
        item.Attributes &= ~FileAttributes.ReadOnly;
        item.Delete();
    }
}

/// <summary>Falha na n-esima gravacao (disco cheio, queda no meio).</summary>
sealed class FailingStream(Stream inner, int failOnWrite) : Stream
{
    int writes;

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (++writes >= failOnWrite) throw new IOException("disco cheio", unchecked((int)0x80070070));
        inner.Write(buffer, offset, count);
    }

    public override void Flush() => inner.Flush();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) => inner.Dispose();
}

/// <summary>Setor defeituoso: ler o cluster indicado falha.</summary>
sealed class BadCluster(byte[] data, long cluster) : MemoryStream(data, writable: false)
{
    public override int Read(Span<byte> buffer)
    {
        Check(buffer.Length);
        return base.Read(buffer);
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        Check(count);
        return base.Read(buffer, offset, count);
    }

    void Check(int count)
    {
        if (Position < (cluster + 1) * 4096 && Position + count > cluster * 4096) throw new IOException("setor defeituoso");
    }
}

/// <summary>Recusa leitura desalinhada, como um volume bruto.</summary>
sealed class SectorStream(byte[] data) : MemoryStream(data, writable: false)
{
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (Position % 4096 != 0 || count % 4096 != 0) throw new IOException("leitura desalinhada");
        return base.Read(buffer, offset, count);
    }
}
