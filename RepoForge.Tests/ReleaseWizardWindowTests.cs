using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.Services;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

[TestClass]
public class ReleaseWizardWindowTests
{
    private sealed class FakeGit : IGitService
    {
        public Task<GitCommitResult> CommitAsync(string repoRoot, string filePath, string message,
            Action<string> onOutput, CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(GitCommitResult.Committed);

        public Task<bool> CreateTagAsync(string repoRoot, string tagName, string? message,
            Action<string> onOutput, CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(true);

        public Task<bool> PushCommitsAsync(string repoRoot, Action<string> onOutput,
            CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(true);

        public Task<bool> PushTagAsync(string repoRoot, string? tagName, Action<string> onOutput,
            CancellationToken cancellationToken = default, int timeoutSeconds = 300)
            => Task.FromResult(true);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var grandChild in Descendants(child))
                yield return grandChild;
        }
    }

    [TestMethod]
    public void Window_RendersPreview_ThenPushConfirmation()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var file = Path.Combine(dir, "version.h");
                File.WriteAllText(file, "inline QString version() { return \"1.0.0\"; }");
                var info = new RepoVersionInfo
                {
                    RepoRoot = dir,
                    IsGitRepo = true,
                    TemplatePath = file,
                    VersionFilePath = file,
                    Major = 2, Minor = 3, Patch = 4
                };
                var vm = new ReleaseWizardViewModel(
                    [info], new ReleaseOptions(true, true, true, true), new FakeGit());
                var window = new ReleaseWizardWindow(vm) { ShowActivated = false };
                window.Show();
                window.UpdateLayout();

                Assert.IsTrue(Descendants(window).OfType<TextBlock>().Any(t => t.Text == "发布预览"),
                    "首屏应是预览步骤。");
                Assert.IsTrue(Descendants(window).OfType<Button>().Any(b => b.Content?.ToString() == "开始发布"),
                    "预览步骤应提供「开始发布」主操作。");
                Assert.IsTrue(Descendants(window).OfType<RepoForge.Controls.WindowTitleBar>().Any(),
                    "发布向导应使用统一窗口壳。");

                vm.StartAsync().GetAwaiter().GetResult();
                window.UpdateLayout();

                Assert.AreEqual(ReleaseStep.PushConfirm, vm.Step);
                Assert.IsTrue(Descendants(window).OfType<TextBlock>().Any(t => t.Text == "确认推送"));
                Assert.IsTrue(Descendants(window).OfType<TextBlock>()
                        .Any(t => t.Text?.Contains("步骤 3 / 4", StringComparison.Ordinal) == true),
                    "步骤指示器必须跟随当前步骤更新。");
                Assert.IsTrue(Descendants(window).OfType<CheckBox>()
                        .Any(c => c.Content?.ToString()?.Contains("同意推送", StringComparison.Ordinal) == true),
                    "Push 必须要求用户显式勾选确认。");
                window.Close();
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join(TimeSpan.FromSeconds(30));
        if (failure != null) throw new AssertFailedException(failure.Message, failure);
    }
}
