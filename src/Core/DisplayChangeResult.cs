namespace Seamline.Core;

/// <summary>Outcome of a display-configuration call: a backend-specific code plus a
/// readable name (Win32: the DISP_CHANGE_* code; Linux: see MutterResults). 0 is success
/// on every backend.</summary>
public readonly record struct DisplayChangeResult(int Code, string Name)
{
    /// <summary>True for code 0 (DISP_CHANGE_SUCCESSFUL on Windows).</summary>
    public bool Succeeded => Code == 0;

    public override string ToString() => $"{Name} ({Code})";
}
