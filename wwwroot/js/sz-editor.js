(() => {
    // До отложенного автофокуса MudEx клавиши могут попасть в body. Передаём
    // фокус окну позиции при появлении в DOM, затем штатный выбор поля работает сам.
    const opened = new WeakSet()
    new MutationObserver(() => {
        const dialog = document.querySelector(".mud-dialog:not([data-mud-extended]):has(.sz-lookup)")
        if (!dialog || opened.has(dialog)) return
        opened.add(dialog)
        if (!dialog.contains(document.activeElement)) dialog.focus({preventScroll:true})
    }).observe(document.body, {childList:true, subtree:true})

    // Firefox посылает pointerleave и pointerenter подсказке при уходе из документа,
    // когда транспорт Blazor уже закрыт, но pagehide ещё не наступил.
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
;
// Отдельная регистрация для конкретного окна. Чужой origin не получает ключ родительской формы.
(() => {
    const attempts = new Map()
    const channels = new Map()
    function forget(child) {
        const item = attempts.get(child)
        if (!item) return
        clearInterval(item.timer)
        attempts.delete(child)
        if (channels.get(item.key) === child) channels.delete(item.key)
    }
    function listen(event) {
        const item = attempts.get(event.source)
        const message = event.data
        if (!item || event.origin !== item.origin || event.source.closed || !message ||
            message.kind !== 'clay.document.changed' || !/^[0-9a-f]{32}$/.test(message.attempt) ||
            message.attempt !== item.attempt || !/^[0-9a-f]{32}$/.test(message.delivery)) return
        const send = () => {
            if (attempts.get(event.source) !== item || event.source.closed) return
            event.source.postMessage({kind:'clay.document.read', attempt:item.attempt, delivery:message.delivery}, item.origin)
        }
        if (item.accepted.has(message.delivery)) return send()
        if (item.pending) return
        item.pending = true
        Promise.resolve(window.clayFormWindow.refreshOpenedChild(event.source,item.registration)).then(ok => {
            if (!ok) return
            item.accepted.add(message.delivery)
            send()
        }).catch(()=>{}).finally(()=>{item.pending=false})
    }
    window.clayDocumentChild = {
        open(url, key, registration, attempt, allowed) {
            const target = new URL(url,document.baseURI)
            if (target.origin !== allowed || !/^https?:$/.test(target.protocol) ||
                target.username || target.password || !/^[0-9a-f]{32}$/.test(attempt)) return false
            const local = target.origin === location.origin
            // Публичный одноразовый идентификатор попытки не является полномочием.
            if (!local) target.searchParams.set('_docAttempt',attempt)
            const child=window.clayFormWindow.openHandle(target.href,key,
                {width:1180,height:840,left:50,top:50,resizable:true},key+'.'+attempt,registration)
            if (!child) return false
            const previous = channels.get(key)
            if (previous) forget(previous)
            if (!local) {
                window.addEventListener('message',listen)
                const timer = setInterval(()=>{if(child.closed)forget(child)},1000)
                attempts.set(child,{registration,attempt,key,origin:target.origin,timer,accepted:new Set()})
                channels.set(key,child)
            }
            return true
        },
        dispose(registration) {
            for(const [child,item] of attempts) if(item.registration===registration) forget(child)
            if(attempts.size===0)window.removeEventListener('message',listen)
        }
    }
})()
