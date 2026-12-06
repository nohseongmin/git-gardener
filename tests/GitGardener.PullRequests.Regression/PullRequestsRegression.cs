using System.Diagnostics;
using System.Reflection;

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
