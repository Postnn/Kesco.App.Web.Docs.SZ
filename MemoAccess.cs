using Clayzor.Lib.Web.Controls.Components.Documents;

namespace Kesco.App.Web.Docs.SZ;

/// <summary>Повторный допуск при возврате из дочернего интерфейса. Отзыв обрабатывает владелец редактора.</summary>
internal static class MemoAccess
{
    internal static async Task<bool> CurrentAsync(IClayDocumentPage page,ClayDocumentEvents events)
    {
        if(events.Lifetime.IsCancellationRequested)return false;
        try
        {
            if(await page.CheckAccessAsync(events.Lifetime))return !events.Lifetime.IsCancellationRequested;
            if(!events.Lifetime.IsCancellationRequested)events.Error("Документ недоступен.",null);
        }
        catch(OperationCanceledException) when(events.Lifetime.IsCancellationRequested){}
        catch(Exception ex)
        {
            if(!events.Lifetime.IsCancellationRequested)events.Error("Не удалось проверить доступ к документу.",ex);
        }
        return false;
    }
}
