using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;

namespace GitGardener;

static class Program
{
    public static Icon AppIcon => SystemIcons.Application;

    [STAThread]
    static void Main()
    {
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        Control.CheckForIllegalCrossThreadCalls = true;

        // 실제 폼을 사용하되 승인과 GitHub 응답만 대체해 외부 PR을 건드리지 않는다.
        using var form = new PullRequestsForm();
        // 비동기 작업이 UI 스레드로 돌아올 수 있도록 숨겨진 창 핸들을 만든다.
        _ = form.Handle;
        var list = Field<CheckedListBox>(form, "_list");
        var status = Field<Label>(form, "_status");
        var mergeable = new OpenPr("owner/repo", 1, "머지 가능", "", false);
        var conflicting = new OpenPr("owner/repo", 2, "충돌", "", true);
        Runner.Open.AddRange([mergeable, conflicting]);
        list.Items.Add(mergeable, true);
        list.Items.Add(conflicting, true);

        CallAndWait(form, "MergeChecked");

        const string failure = "머지 실패 owner/repo#2: 충돌로 머지할 수 없습니다.";
        const string expected = "머지 1건, 실패 1건\n" + failure;
        if (MessageBox.Calls != 1 || !Runner.Attempted.SequenceEqual([mergeable, conflicting]))
            throw new InvalidOperationException("선택한 PR 두 건이 승인 후 각각 처리되어야 합니다.");
        if (Runner.Loads != 1 || list.Items.Count != 1 || !ReferenceEquals(list.Items[0], conflicting) || status.Text != "1건")
            throw new InvalidOperationException("머지 후 목록이 새로고침되어 실패한 PR만 남아야 합니다.");
        if (!HasText(form, expected))
            throw new InvalidOperationException("한 건 성공 후 다른 PR이 충돌 예외로 실패하면 건수와 실패한 저장소·PR 번호·오류 내용이 창에 함께 표시되어야 합니다.");
        if (!Log.Messages.Contains(failure))
            throw new InvalidOperationException("창에 표시한 머지 실패 내용은 기존처럼 로그에도 남아야 합니다.");

        CallAndWait(form, "Load");
        if (Runner.Loads != 2 || !HasText(form, expected))
            throw new InvalidOperationException("다시 새로고침해도 머지 결과가 유지되어야 합니다.");

        Runner.FailLoad = true;
        CallAndWait(form, "Load");
        if (status.Text != "읽지 못했습니다: 목록 조회 실패" || !HasText(form, expected))
            throw new InvalidOperationException("목록 조회 실패 시 조회 오류와 이전 머지 결과를 함께 표시해야 합니다.");

        Runner.FailLoad = false;
        var resolved = conflicting with { Conflicting = false };
        Runner.Open[0] = resolved;
        CallAndWait(form, "Load");
        CallAndWait(form, "MergeChecked");
        if (MessageBox.Calls != 2 || !Runner.Attempted.SequenceEqual([mergeable, conflicting, resolved]))
            throw new InvalidOperationException("재시도는 승인 후 충돌이 해소된 최신 PR 한 건만 처리해야 합니다.");
        if (!HasText(form, "머지 1건 완료") || HasText(form, expected) || list.Items.Count != 0)
            throw new InvalidOperationException("재시도가 모두 성공하면 이전 실패 내역 대신 성공 결과가 표시되고 목록은 비어야 합니다.");

        RefreshKeepsCheckedPullRequests();
        BrowserFailureShowsCopyableUrl();
    }

    static void BrowserFailureShowsCopyableUrl()
    {
        Runner.Open.Clear();
        var first = new OpenPr("owner/repo", 1, "첫 번째", "https://example.test/owner/repo/pull/1", false);
        var second = first with { Number = 2, Url = "https://example.test/owner/repo/pull/2" };
        Runner.Open.AddRange([first, second]);
        using var form = new PullRequestsForm();
        form.Show();
        CallAndWait(form, "Load");
        var list = Field<CheckedListBox>(form, "_list");
        var open = Field<Button>(form, "_open");
        list.SelectedIndex = -1;
        open.PerformClick();
        if (Process.Calls != 0)
            throw new InvalidOperationException("선택한 PR이 없으면 브라우저를 실행하지 않아야 합니다.");
        var status = Field<Label>(form, "_status");
        if (status.Text != "브라우저에서 열 PR을 선택하세요." || !status.Visible)
            throw new InvalidOperationException("열린 PR 목록에서 행을 선택하지 않고 열기를 누르면 선택 안내가 창에 표시되어야 합니다.");

        Exception[] errors =
        [
            new Win32Exception(1155, "기본 브라우저가 없습니다."),
            new InvalidOperationException("브라우저 실행 상태가 올바르지 않습니다."),
        ];
        for (var i = 0; i < errors.Length; i++)
        {
            var pr = Runner.Open[i];
            list.SelectedIndex = i;
            Process.Failure = errors[i];
            open.PerformClick();

            var expected = $"브라우저를 열지 못했습니다. 직접 여세요: {errors[i].Message}";
            if (!HasText(form, expected) || !HasText(form, pr.Url))
                throw new InvalidOperationException($"{errors[i].GetType().Name}으로 브라우저 실행이 실패하면 같은 PR 창에 원인과 해당 URL이 표시되어야 합니다.");
            if (Process.Calls != i + 1 || Process.LastStart is not { UseShellExecute: true } start || start.FileName != pr.Url)
                throw new InvalidOperationException("선택한 PR의 URL을 기존처럼 셸로 열어야 합니다.");
            if (!Log.Messages.Contains($"브라우저를 열지 못했습니다. 직접 여세요: {pr.Url}  ({errors[i].Message})"))
                throw new InvalidOperationException("브라우저 실행 실패 원인과 URL은 기존처럼 로그에도 남아야 합니다.");

            var url = Field<TextBox>(form, "_openUrl");
            if (!Field<TableLayoutPanel>(form, "_openFailure").Visible || !url.Visible || !url.ReadOnly || !url.ShortcutsEnabled)
                throw new InvalidOperationException("실패한 URL은 창에 보이고 선택해 복사할 수 있는 읽기 전용 입력란이어야 합니다.");
            var copy = Field<Button>(form, "_copyUrl");
            if (!copy.Visible || !copy.Enabled)
                throw new InvalidOperationException("실패한 URL을 복사하는 버튼이 보여야 합니다.");
            copy.PerformClick();
            if (Clipboard.CopiedText != pr.Url)
                throw new InvalidOperationException("URL 복사는 이전 PR이나 오류 문구가 아닌 방금 실패한 PR의 주소만 복사해야 합니다.");
        }

        Clipboard.Failure = new ExternalException("클립보드가 사용 중입니다.");
        Field<Button>(form, "_copyUrl").PerformClick();
        const string copyFailure = "URL을 복사하지 못했습니다. 주소를 선택해 복사하세요: 클립보드가 사용 중입니다.";
        if (!HasText(form, copyFailure) || !HasText(form, second.Url) || !Log.Messages.Contains(copyFailure))
            throw new InvalidOperationException("클립보드 복사가 실패해도 원인을 안내하고 직접 복사할 URL을 유지해야 합니다.");
        Clipboard.Failure = null;

        Process.Failure = null;
        open.PerformClick();
        if (Process.Calls != 3 || Field<TableLayoutPanel>(form, "_openFailure").Visible)
            throw new InvalidOperationException("브라우저 재실행이 성공하면 이전 실패 안내와 URL 복사 영역을 숨겨야 합니다.");
    }

    static void RefreshKeepsCheckedPullRequests()
    {
        Runner.FailLoad = false;
        Runner.Open.Clear();
        using var form = new PullRequestsForm();
        _ = form.Handle;
        var list = Field<CheckedListBox>(form, "_list");
        var first = new OpenPr("owner/repo", 1, "첫 번째", "", false);
        var second = new OpenPr("owner/repo", 2, "두 번째", "", false);
        var uncheckedPr = new OpenPr("owner/repo", 3, "미선택", "", false);
        list.Items.Add(first, true);
        list.Items.Add(second, true);
        list.Items.Add(uncheckedPr);

        var updatedFirst = first with { Title = "제목 변경", Conflicting = true };
        var updatedSecond = second with { Title = "검토 완료" };
        Runner.Open.AddRange([updatedSecond, uncheckedPr, updatedFirst]);
        CallAndWait(form, "Load");
        if (!list.Items.Cast<OpenPr>().SequenceEqual(Runner.Open)
            || !list.CheckedItems.Cast<OpenPr>().SequenceEqual([updatedSecond, updatedFirst]))
            throw new InvalidOperationException("순서와 제목, 충돌 여부가 바뀌어도 같은 저장소·번호의 PR 두 건은 체크가 유지되어야 합니다.");

        var otherRepo = new OpenPr("owner/other", 2, "다른 저장소의 같은 번호", "", false);
        var otherOwner = new OpenPr("other/repo", 1, "다른 소유자의 같은 번호", "", false);
        var newPr = new OpenPr("owner/repo", 4, "새 PR", "", false);
        Runner.Open.Clear();
        Runner.Open.AddRange([otherRepo, otherOwner, newPr, updatedFirst, uncheckedPr]);
        CallAndWait(form, "Load");
        if (!list.Items.Cast<OpenPr>().SequenceEqual(Runner.Open)
            || !list.CheckedItems.Cast<OpenPr>().SequenceEqual([updatedFirst]))
            throw new InvalidOperationException("닫힌 PR은 사라지고 기존 미선택 PR과 새 PR은 체크되지 않아야 합니다.");

        Runner.Open.Clear();
        CallAndWait(form, "Load");
        if (list.Items.Count != 0 || list.CheckedItems.Count != 0)
            throw new InvalidOperationException("열린 PR이 없으면 목록과 체크가 모두 비어야 합니다.");
    }

    static T Field<T>(PullRequestsForm form, string name) =>
        (T)(typeof(PullRequestsForm).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(form)
            ?? throw new InvalidOperationException($"필드를 찾지 못했습니다: {name}"));

    static void CallAndWait(PullRequestsForm form, string method)
    {
        var action = typeof(PullRequestsForm).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"메서드를 찾지 못했습니다: {method}");
        // DoEvents가 끝나면 UI 동기화 컨텍스트가 복원되므로 작업도 메시지 처리 안에서 시작한다.
        var invoked = false;
        form.BeginInvoke((Action)(() =>
        {
            action.Invoke(form, null);
            invoked = true;
        }));
        var elapsed = Stopwatch.StartNew();
        do
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(15))
                throw new TimeoutException($"{method} 작업이 완료되지 않았습니다.");
            Application.DoEvents();
            Thread.Sleep(1);
        }
        while (!invoked || Field<bool>(form, "_busy"));
    }

    static bool HasText(Control control, string text)
    {
        if (control.Text == text) return true;
        foreach (Control child in control.Controls)
            if (HasText(child, text)) return true;
        return false;
    }
}

sealed record OpenPr(string Repo, int Number, string Title, string Url, bool Conflicting)
{
    public string Display => $"{Repo} #{Number}  {Title}";
}

static class Runner
{
    public static readonly List<OpenPr> Open = [];
    public static readonly List<OpenPr> Attempted = [];
    public static int Loads;
    public static bool FailLoad;

    public static Task MergePullRequestAsync(OpenPr pr, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Attempted.Add(pr);
        if (pr.Conflicting) return Task.FromException(new InvalidOperationException("충돌로 머지할 수 없습니다."));
        Open.Remove(pr);
        return Task.CompletedTask;
    }

    public static Task<IReadOnlyList<OpenPr>> ListOpenPullRequestsAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        Loads++;
        return FailLoad
            ? Task.FromException<IReadOnlyList<OpenPr>>(new InvalidOperationException("목록 조회 실패"))
            : Task.FromResult<IReadOnlyList<OpenPr>>(Open.ToList());
    }
}

static class MessageBox
{
    public static int Calls;

    public static DialogResult Show(string text, string caption, MessageBoxButtons buttons,
        MessageBoxIcon icon, MessageBoxDefaultButton defaultButton)
    {
        Calls++;
        return DialogResult.OK;
    }
}

static class Log
{
    public static readonly List<string> Messages = [];
    public static void Write(string message) => Messages.Add(message);
}

// 실제 폼의 Process.Start와 Clipboard.SetText만 대체해 브라우저나 클립보드를 건드리지 않는다.
static class Process
{
    public static int Calls;
    public static ProcessStartInfo? LastStart;
    public static Exception? Failure;

    public static void Start(ProcessStartInfo startInfo)
    {
        Calls++;
        LastStart = startInfo;
        if (Failure is not null) throw Failure;
    }
}

static class Clipboard
{
    public static string? CopiedText;
    public static ExternalException? Failure;

    public static void SetText(string text)
    {
        if (Failure is not null) throw Failure;
        CopiedText = text;
    }
}
