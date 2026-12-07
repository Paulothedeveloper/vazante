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

    public string LockName { get; init; } = OpLock.Operation;
    public Func<string, FileId?> Identify { get; init; } = Native.Identify;
    public Func<string, Stream> OpenAppend { get; init; } = p => new FileStream(p, FileMode.Append, FileAccess.Write, FileShare.Read, 1);

    public string JournalDir => Path.Combine(DataDir, "diarios");
    public ActivityLog Activity => new(DataDir);
}
