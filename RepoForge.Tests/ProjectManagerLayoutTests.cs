using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using RepoForge.Models;
using RepoForge.ViewModels;
using RepoForge.Views;

namespace RepoForge.Tests;

/// <summary>工程管理器脚本页按钮/勾选布局回归，防止固定宽度再次裁切中文。</summary>
[TestClass]
public class ProjectManagerLayoutTests
{
    [TestMethod]
    public void ScriptAddRemoveButtons_AutoSizeAndStayInsidePanel()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "repoforge-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            ProjectManagerWindow? window = null;
            try
            {
                var file = Path.Combine(dir, "Demo.csproj");
                File.WriteAllText(file, "<Project Sdk=\"Microsoft.NET.Sdk\" />");
                var project = new ProjectItem { Name = "Demo", FilePath = file };
                project.Scripts.Add(new ScriptEntry
                {
                    Name = "build.ps1",
                    ScriptPath = Path.Combine(dir, "build.ps1")
                });

                window = new ProjectManagerWindow
                {
                    DataContext = new ProjectManagerViewModel([project]),
                    Width = 760,
                    Height = 600,
                    ShowActivated = false
                };
                window.Show();
                window.UpdateLayout();

                var projectList = Descendants(window).OfType<ListBox>()
                    .First(lb => lb.Items.OfType<ProjectManagerItemViewModel>().Any());
                projectList.SelectedIndex = 0;
                window.UpdateLayout();

                var tabs = Descendants(window).OfType<TabControl>().Single();
                tabs.SelectedIndex = 2;
                window.UpdateLayout();

                var scriptList = Descendants(window).OfType<ListBox>()
                    .First(lb => lb.Items.OfType<ScriptEntryViewModel>().Any());
                scriptList.SelectedIndex = 0;
                window.UpdateLayout();

                var add = Descendants(window).OfType<Button>()
                    .Single(b => (b.Content as string) == "+ 添加");
                var remove = Descendants(window).OfType<Button>()
                    .Single(b => (b.Content as string) == "− 移除");

                Assert.IsTrue(double.IsNaN(add.Width) && double.IsNaN(remove.Width),
                    "添加/移除按钮必须自适应宽度，不能写死 64px 导致中文被裁切。");
                Assert.IsTrue(add.ActualWidth >= 80 && remove.ActualWidth >= 80,
                    "最小窗口下两个按钮应各自获得足够宽度。");
                Assert.IsTrue(add.IsVisible && remove.IsVisible);
                AssertInsideWindow(window, add);
                AssertInsideWindow(window, remove);

                var scriptCheck = Descendants(window).OfType<CheckBox>()
                    .FirstOrDefault(c => c.DataContext is ScriptEntryViewModel);
                Assert.IsNotNull(scriptCheck, "脚本页应渲染脚本勾选。");
                Assert.AreEqual(HorizontalAlignment.Left, scriptCheck!.HorizontalAlignment,
                    "脚本 CheckBox 不应拉伸到整行，右侧空白不可点击。");
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                if (window?.IsLoaded == true) window.Close();
                try { Directory.Delete(dir, true); } catch { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(30)), "工程管理器布局测试超时。");
        if (failure != null) throw new AssertFailedException(failure.ToString(), failure);
    }

    private static void AssertInsideWindow(Window window, FrameworkElement element)
    {
        var bounds = element.TransformToAncestor(window)
            .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
        Assert.IsTrue(bounds.Left >= 0 && bounds.Top >= 0 &&
                      bounds.Right <= window.ActualWidth + 1 &&
                      bounds.Bottom <= window.ActualHeight + 1,
            $"{element} 超出窗口边界：{bounds}，窗口 {window.ActualWidth}x{window.ActualHeight}。");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
}
