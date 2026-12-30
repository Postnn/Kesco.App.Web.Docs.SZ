// Firefox посылает pointerleave и pointerenter подсказке при уходе из документа,
// когда транспорт Blazor уже закрыт, но pagehide ещё не наступил.
(() => {
    let leaving
    window.addEventListener("beforeunload", () => {
        leaving?.abort()
        const owner = leaving = new AbortController()
        const options = {capture: true, signal: owner.signal}
        const resume = () => owner.abort()
        const stopHover = event => {
            const target = event.target
            // Firefox может передать соседний элемент в relatedTarget при уходе с чистой страницы.
            if (!(target instanceof Element) ||
                !target.matches(".mud-tooltip-root") ||
                !target.closest(".sz-editor,.sz-master,.clay-page-bar") ||
                target.closest(".clay-tree,[role=tree]")) return
            // В таблице принадлежат форме только собственные команды позиций из RowActions.
            if (target.closest(".clay-grid,[role=grid]") &&
                !target.parentElement?.hasAttribute("data-sz-position-actions")) return
            event.stopPropagation()
        }
        // Не трогаем отмену навигации, фокус, изменение поля и защитную запись.
        // Если пользователь остался, первая обычная активность возвращает подсказки.
        for (const name of ["pagehide","pageshow","pointermove","pointerdown","keydown","focusin"])
            window.addEventListener(name, resume, options)
        window.addEventListener("pointerleave", stopHover, options)
        window.addEventListener("pointerenter", stopHover, options)
        const timer = window.setTimeout(resume, 1500)
        owner.signal.addEventListener("abort", () => window.clearTimeout(timer), {once:true})
    })
})()
