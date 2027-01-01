namespace Vazante.Core;

/// <summary>
/// Tudo que um servico destrutivo toca vem daqui, sem valor padrao para raizes: os testes injetam pastas
/// temporarias. As localizacoes reais ficam em <see cref="KnownLocations"/>.
/// </summary>
/// <param name="DataDir">Diarios e atividade.</param>
/// <param name="VolumeRootOf">Raiz do volume de um caminho; a quarentena fica dentro dela.</param>
public sealed record Env(string DataDir, Func<string, string> VolumeRootOf)
{
    public const string QuarantineName = "_VAZANTE-QUARENTENA";

    /// <summary>
    /// Raiz de outro disco que recebe a quarentena (raiz de origem, bytes). Null: fica no disco de origem,
    /// e o espaco so volta ao esvaziar a quarentena.
    /// </summary>
    public Func<string, long, string?> OtherDisk { get; init; } = (_, _) => null;

    public string LockName { get; init; } = OpLock.Operation;
    public Func<string, FileId?> Identify { get; init; } = Native.Identify;
    public Func<string, Stream> OpenAppend { get; init; } = p => new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.Read, 1);

    /// <summary>
    /// Instancia elevada somente-recuperacao nao grava diario nem atividade: a pasta e gravavel pelo usuario e um link ali
    /// viraria escrita com privilegio.
    /// </summary>
    public bool Elevated { get; init; } = Startup.IsElevated();

    /// <summary>Indica se o processo possui privilegio real de Administrador para leitura direta de volumes brutos (NTFS/exFAT/RAW).</summary>
    public bool CanAccessRawVolumes { get; init; } = Startup.IsElevated();

    public string JournalDir => Path.Combine(DataDir, "diarios");
    public ActivityLog Activity => new(DataDir, Elevated);
    public DiagnosticLog Diag => new(DataDir, Elevated);

    /// <summary>Instancia elevada so faz Recuperacao.</summary>
    internal void RefuseElevated()
    {
        if (Elevated) throw new InvalidOperationException("instancia elevada so faz recuperacao");
    }
}
