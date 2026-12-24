using System.Security.Cryptography;
using System.Text;
using Aeris.Core;
using Aeris.Vision;
using Aeris.Web;
using Aeris.Windows;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed class PageUnavailable : Exception;

    bool CanReadPage(AppWindow? window) => window != null && window.Surface.Tab != null &&
        Workspace.Tabs.Get(window.Handle) == window && Workspace.Allows(window, false, Tool.Integration);

    async Task<View> ExaminePage(Job job, AppWindow page)
    {
        if (!CanReadPage(page)) throw new PageUnavailable();
        var viewport = await Viewport.Read(this, page, job.Cancellation) ?? throw new PageUnavailable();
        var captions = viewport.Captions();
        string text = HideLocalPaths(Privacy.Clean($"{page.Surface.Site}\n{viewport.Text}"));
        if (text.Contains(Privacy.Hidden)) throw new PageUnavailable();
        string state = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
        return new(page, Screen, Protection.Revision, $"{page.Version}/{state}", text)
        {
            Page = viewport, Lines = captions.Select(c => new WordLine(c.Text, c.Bounds)).ToArray(),
            StatusLines = [.. captions.Select(c => c.Text)],
            Rows = ScreenRow.Arrange(captions)
        };
    }
}
