using Aeris.Core;
using Aeris.Files;

namespace Aeris;

internal sealed partial class Desktop
{
    sealed partial class AgentRun
    {
        async Task<Report> FolderTurn(Step step, View view)
        {
            var options = desk.Options;
            if (!desk.Unrestricted && !desk.Matches(view) ||
                !options.Tools.Contains(Tool.Integration) || step.Files is not { } query ||
                !desk.Unrestricted && query.Contains != null && !goal.Contains(query.Contains, StringComparison.OrdinalIgnoreCase))
                return new("Уточните имя папки и действие с файлами.", true);

            var ct = job.Cancellation;
            LocalFolder? source, output;
            try
            {
                source = await Task.Run(() => LocalFolder.Resolve(options.Folders, query.Folder, goal), ct);
                output = query.Destination == null ? null :
                    await Task.Run(() => LocalFolder.Resolve(options.Folders, query.Destination, goal), ct);
            }
            catch (Exception ex) when (ex is ToolProblem or IOException or UnauthorizedAccessException or ArgumentException)
            { return new("Не удалось открыть локальную папку Windows.", true); }
            if (source == null || query.Copies && ((!desk.Unrestricted && output is not { AllowCopies: true }) || output == null || source.Identity == output.Identity))
                return new("Нет разрешения для выбранных папок.", true);

            var surface = new Surface("AERIS", source.Identity);
            bool Valid(Permit permit) => desk.Control.Valid(permit) && ReferenceEquals(options, desk.Options) &&
                desk.screenRevision == location && desk.Protection.Revision == view.Rules &&
                desk.Protection.Allows(surface);
            bool started = false;
            try
            {
                var permit = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
                if (!Valid(permit)) return new(Changed, true);
                desk.Trace?.Invoke("folder-read");
                var (listing, proposal) = await Task.Run(async () =>
                {
                    using var access = source.Open();
                    var found = FolderListing.Read(source, query, ct, desk.Unrestricted);
                    if (output == null) return (found, (CopyDocument?)null);
                    using var destination = output.Open();
                    return (found, await CopyDocument.Prepare(found.Selected!, output, ct));
                }, ct);
                if (!Valid(permit)) return new("Доступ к папкам изменился. Повторите запрос.", true);
                if (proposal == null || output == null)
                    return Report.Confirmed(listing.Text) with { Speak = step.Complete, LocalOnly = !desk.Unrestricted };

                Review? approval = null;
                if (!desk.Unrestricted)
                {
                    approval = Review.Groups(job, [proposal.Proposal(surface, step.Impact)]).Single();
                    if (!await desk.Ask(job, approval, "Создать копию файла? Проверьте источник и назначение."))
                        return Report.Cancelled;
                }
                var approved = await desk.Control.WaitAsync(job, waiting: desk.Waiting);
                if (!Valid(approved)) return new(Changed, true);
                desk.Trace?.Invoke("folder-recheck");
                return await Task.Run(async () =>
                {
                    using var access = source.Open();
                    using var destination = output.Open();
                    var current = FolderListing.Read(source, query, ct, desk.Unrestricted).Selected!;
                    using var locked = File.Open(LocalDocument.Local(current.FullName), FileMode.Open, FileAccess.Read, FileShare.Read);
                    var live = await CopyDocument.Prepare(current, output, ct);
                    if (!Valid(approved) || proposal != live || approval != null && !approval.Consume(job, live.Proposal(surface, step.Impact)))
                        return new Report("Выбор или доступ изменился. Копию не создавал.", true);
                    started = true;
                    if (!await live.Copy(() => Valid(approved), ct)) return Report.Unknown;
                    return Report.Confirmed($"Копия проверена в папке «{output.Name}». {current.Name}") with { LocalOnly = !desk.Unrestricted };
                }, ct);
            }
            catch (ToolProblem problem) { return new(problem.Message, true) { LocalOnly = !desk.Unrestricted }; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                return started ? Report.Unknown : new("Не удалось открыть выбранную папку или файл. Проверьте путь и права.", true);
            }
        }
    }
}
