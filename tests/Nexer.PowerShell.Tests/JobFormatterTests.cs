using System.Management.Automation;

namespace Nexer.PowerShell.Tests;

/// <summary>The formatters hold back the start of a table; nothing may stay hidden or come out twice for it.</summary>
public sealed class JobFormatterTests : IDisposable
{
    private readonly List<string> written = [];
    private readonly JobFormatter formatter;

    public JobFormatterTests() => formatter = new JobFormatter(80, text =>
    {
        lock (written) written.Add(text);
    });

    public void Dispose() => formatter.Dispose();

    private string Text
    {
        get
        {
            lock (written) return string.Concat(written);
        }
    }

    private void WaitFor(string text) => Assert.True(
        SpinWait.SpinUntil(() => Text.Contains(text, StringComparison.Ordinal), TimeSpan.FromSeconds(10)), $"No '{text}' in:\n{Text}");

    private void Output(object value) => formatter.Add(new JobEntry(JobStream.Output, value));

    private void Row(string column, string value)
    {
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty(column, value));
        row.Properties.Add(new PSNoteProperty("Size", 1));
        Output(row);
    }

    private void AssertOnceInOrder(params string[] texts)
    {
        string all = Text;
        int previous = -1;
        foreach (string text in texts)
        {
            int at = all.IndexOf(text, StringComparison.Ordinal);
            Assert.True(at > previous && all.LastIndexOf(text, StringComparison.Ordinal) == at, $"'{text}' in:\n{all}");
            previous = at;
        }
    }

    [Theory]
    [InlineData("starting")]
    [InlineData(12345)]
    public void ShowsARowThatFollowsText(object text)
    {
        Output(text);
        Row("Item", "alpha");
        WaitFor("alpha");
        Row("Item", "beta");
        WaitFor("beta");
        AssertOnceInOrder(text.ToString()!, "Item", "alpha", "beta");
    }

    [Fact]
    public void LeavesObjectsOfOtherTypesToPowerShell()
    {
        // A table that is running takes them in as blank rows. They are not held back, so not to be previewed either.
        Row("Item", "alpha");
        WaitFor("alpha");
        Output(new Version(1, 2));
        Thread.Sleep(500);
        Row("Item", "beta");
        WaitFor("beta");
        Assert.DoesNotContain("Major", Text);
        AssertOnceInOrder("Item", "alpha", "beta");
    }

    [Fact]
    public void ShowsARowThatFollowsATableOfAnotherType()
    {
        Output(new Version(1, 2));
        WaitFor("Major");
        Row("Item", "alpha");
        WaitFor("alpha");
        AssertOnceInOrder("Major", "Item", "alpha");
    }

    [Fact]
    public void ShowsARowThatFollowsAWarningAtOnce()
    {
        Row("Item", "alpha");
        formatter.Add(new JobEntry(JobStream.Warning, new WarningRecord("careful")));
        Row("Item", "beta");
        WaitFor("beta");
        AssertOnceInOrder("Item", "alpha", "careful", "beta");
    }

    [Fact]
    public void KeepsBlankLinesBetweenText()
    {
        foreach (string line in new[] { "one", "", "two" }) Output(line);
        WaitFor("two");
        Assert.Equal("one\n\ntwo\n", Text.Replace("\e[0m", "", StringComparison.Ordinal));
    }
}
