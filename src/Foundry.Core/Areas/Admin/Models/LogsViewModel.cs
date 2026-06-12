namespace Foundry.Core.Areas.Admin.Models;

/// <summary>
/// View model for the Serilog log viewer: the available daily files (newest first), the currently selected
/// file, the active level filter, the tailed (and level-filtered) lines, and the resolved log directory
/// (shown so an operator can see exactly where the files live).
/// </summary>
/// <param name="Files">Available <c>foundry-*.log</c> file names, newest first.</param>
/// <param name="SelectedFile">The file being shown (most recent when none was requested), or null if none exist.</param>
/// <param name="Level">The active level filter token (INF/WRN/ERR), or null for "all".</param>
/// <param name="Lines">The tailed, level-filtered lines of the selected file.</param>
/// <param name="LogDir">The resolved log directory (mirrors Program.cs Serilog:LogDir resolution).</param>
public sealed record LogsViewModel(
    IReadOnlyList<string> Files,
    string? SelectedFile,
    string? Level,
    IReadOnlyList<string> Lines,
    string LogDir);
