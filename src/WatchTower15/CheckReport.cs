using System.Text;

namespace WatchTower15;

/// <summary>
/// What <see cref="WatchTower15Client.CheckAsync"/> or <see cref="WatchTower15Client.CheckReachabilityAsync(CancellationToken)"/> found (D23; PHP's
/// <c>vendor/bin/watchtower15 test</c>): each check's outcome and the exit code PHP's command answers.
/// </summary>
public sealed class CheckReport
{
    /// <summary>A report; the SDK makes one per check, a test builds one to stand for it.</summary>
    /// <param name="exitCode">0 when every check passed, 1 when one failed, 2 when nothing could be checked.</param>
    /// <param name="checks">The checks made, in order.</param>
    /// <param name="problem">Why nothing could be checked (<paramref name="exitCode"/> 2), else null.</param>
    public CheckReport(int exitCode, IReadOnlyList<CheckResult> checks, string? problem = null)
    {
        ExitCode = exitCode;
        Checks = checks ?? throw new ArgumentNullException(nameof(checks));
        Problem = problem;
    }

    /// <summary>0 when every check passed (a note included), 1 when one failed, 2 when nothing could be checked: PHP's exit codes.</summary>
    public int ExitCode { get; }

    /// <summary>Whether every check passed.</summary>
    public bool Ok => ExitCode == 0;

    /// <summary>The checks made, in order.</summary>
    public IReadOnlyList<CheckResult> Checks { get; }

    /// <summary>Why nothing could be checked (<see cref="ExitCode"/> 2), else null.</summary>
    public string? Problem { get; }

    /// <summary>The report as PHP's command prints it: one line per check (<c>[ok  ]</c>, <c>[note]</c> or <c>[FAIL]</c>), then the verdict.</summary>
    /// <returns>The lines.</returns>
    public override string ToString()
    {
        if (Problem is not null)
        {
            return Problem;
        }

        var text = new StringBuilder();
        foreach (var check in Checks)
        {
            var mark = check.Status == "ok" ? "ok  " : check.Status == "not_checked_remotely" ? "note" : "FAIL";
            text.Append('[').Append(mark).Append("] ").Append(check.Label).Append(": ").Append(check.Text).Append('\n');
        }

        return text.Append(Ok ? "All checks passed." : "A check failed.").ToString();
    }

    /// <summary>The report from its checks: 0 when each is <c>ok</c> or <c>not_checked_remotely</c>, else 1.</summary>
    internal static CheckReport Of(IReadOnlyList<CheckResult> checks)
        => new(checks.All(c => c.Status is "ok" or "not_checked_remotely") ? 0 : 1, checks);
}

/// <summary>One check's outcome.</summary>
public sealed class CheckResult
{
    /// <summary>A check's outcome.</summary>
    /// <param name="name"><c>api_key</c>, <c>metrics_token</c>, <c>logs_token</c>, <c>api</c> or <c>ingest</c>.</param>
    /// <param name="label">The name as a person reads it.</param>
    /// <param name="status"><c>ok</c>, <c>not_checked_remotely</c>, <c>not_reached</c>, <c>proxy</c>, <c>refused</c> or <c>failed</c>.</param>
    /// <param name="text">What the check found.</param>
    public CheckResult(string name, string label, string status, string text)
    {
        Name = name ?? throw new ArgumentNullException(nameof(name));
        Label = label ?? throw new ArgumentNullException(nameof(label));
        Status = status ?? throw new ArgumentNullException(nameof(status));
        Text = text ?? throw new ArgumentNullException(nameof(text));
    }

    /// <summary><c>api_key</c>, <c>metrics_token</c>, <c>logs_token</c>, <c>api</c> or <c>ingest</c>.</summary>
    public string Name { get; }

    /// <summary>The name as a person reads it.</summary>
    public string Label { get; }

    /// <summary><c>ok</c>, <c>not_checked_remotely</c>, <c>not_reached</c>, <c>proxy</c>, <c>refused</c> or <c>failed</c>.</summary>
    public string Status { get; }

    /// <summary>What the check found.</summary>
    public string Text { get; }
}
