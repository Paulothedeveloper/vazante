using System.Diagnostics;
using System.Security.Principal;

namespace Vazante.Core;

/// <summary>Normal: app comum. Recovery: so a tela de Recuperacao. As outras duas: so aviso.</summary>
public enum StartMode { Normal, Recovery, ElevationFailed, ElevatedWarning }

public static class Startup
{
    public const string RecoveryArg = "--recuperacao", ElevatedArg = "--ja-elevado", FullAdminArg = "--modo-completo";

    public static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }

    /// <summary>Um usuario sem admin consegue criar arquivo nesta pasta? (testa criando um que se apaga ao fechar)</summary>
    public static bool IsWritable(string folder)
    {
        try
        {
            using var probe = new FileStream(Path.Combine(folder, Path.GetRandomFileName()), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    public static StartMode Decide(bool elevated, IReadOnlyList<string> args) =>
        elevated
            ? args.Contains(FullAdminArg) ? StartMode.Normal
            : args.Contains(RecoveryArg) ? StartMode.Recovery
            : StartMode.ElevatedWarning
        : args.Contains(ElevatedArg) ? StartMode.ElevationFailed
        : StartMode.Normal;

    /// <summary>Pedido de UAC para abrir a Recuperacao. Null se ja tentamos: nunca relanca em laco.</summary>
    public static ProcessStartInfo? ElevationRequest(string exe, IReadOnlyList<string> args) =>
        args.Contains(ElevatedArg) ? null
        : new ProcessStartInfo(exe, $"{RecoveryArg} {ElevatedArg}") { UseShellExecute = true, Verb = "runas" };

    /// <summary>Pedido unico de UAC para abrir o Vazante completo ja como Administrador (sem segunda janela nem botao de elevar).</summary>
    public static ProcessStartInfo? FullAdminElevationRequest(string exe, IReadOnlyList<string> args) =>
        args.Contains(ElevatedArg) || args.Contains(RecoveryArg) ? null
        : new ProcessStartInfo(exe, $"{FullAdminArg} {ElevatedArg}") { UseShellExecute = true, Verb = "runas" };
}
