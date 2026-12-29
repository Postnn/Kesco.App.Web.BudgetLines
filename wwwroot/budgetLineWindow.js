// Клиент V3 читает cookie через unescape после закрытия модального окна.
window.budgetLineWindow = {
    scroll() { return document.querySelector('.clay-tree-scroll')?.scrollTop ?? 0; },
    restore(offset) {
        const panel = document.querySelector('.clay-tree-scroll');
        if (!panel) return;
        const observer = new MutationObserver(() => { panel.scrollTop = offset; });
        observer.observe(panel, {childList:true, subtree:true});
        panel.scrollTop = offset;
        setTimeout(() => observer.disconnect(), 900);
    },
    async notify(id) {
        const registration = new URL(location.href).searchParams.get("_clayParentRefresh");
        if (!registration) return true;
        try { return !!(await window.opener?.clayFormWindow?.refreshOpenedChild(window, registration)); }
        catch { return false; }
    },
    close() {
        if (window.opener) window.close();
        else if (history.length > 1) history.back();
        else location.replace(new URL("search.aspx", document.baseURI));
    },
    acquire() {
        this.address = location.href;
        if (!navigator.locks || !window.opener) return;
        navigator.locks.request("budgetlines-v3-result", { ifAvailable: true }, lock => {
            if (!lock) return;
            this.owner = window.opener;
            return new Promise(resolve => window.addEventListener("pagehide", () => {
                this.owner = null;
                resolve();
            }, { once: true }));
        });
    },
    returnItems(requestId, value) {
        const opener = window.opener;
        if (!opener || opener.closed || !/^[a-f\d]{32}$/i.test(requestId) || !Array.isArray(value)) return false;
        const query = new Map();
        for (const [name, item] of new URLSearchParams(location.search)) {
            const key = name.toLowerCase();
            if (!['return', 'requestid', 'returnorigin', 'returnack', 'returnformat'].includes(key)) continue;
            if (query.has(key)) return false;
            query.set(key, item);
        }
        const mode = query.get('return');
        if (query.get('requestid') !== requestId || !['1', '2', '3'].includes(mode) ||
            (mode === '1' && value.length !== 1) ||
            (query.get('returnformat') !== null && query.get('returnformat') !== 'items')) return false;
        let origin;
        try { origin = opener.location.origin; }
        catch (_) { origin = document.referrer ? new URL(document.referrer).origin : null; }
        if (!origin || origin === 'null' || query.get('returnorigin') !== origin) return false;
        const message = { type: 'clay-select-return', requestId, value };
        if (query.get('returnack') !== '1') {
            try { opener.postMessage(message, origin); return true; }
            catch { return false; }
        }
        const context = location.href;
        let prepared = this.preparedItems;
        if (prepared?.context !== context || prepared.opener !== opener) {
            prepared = { context, opener, revision: 1, json: null, sending: null };
            this.preparedItems = prepared;
        }
        const json = JSON.stringify(value);
        if (prepared.json !== null && prepared.json !== json) return false;
        if (prepared.sending) return prepared.sending;
        prepared.json = json;
        message.revision = prepared.revision;
        message.receipt = Array.from(crypto.getRandomValues(new Uint8Array(16)), n => n.toString(16).padStart(2, '0')).join('');
        prepared.sending = new Promise(resolve => {
            const finish = decision => {
                window.removeEventListener('message', onAck);
                window.clearTimeout(timeout);
                if (decision === 'Rejected') {
                    prepared.revision++;
                    prepared.json = null;
                }
                resolve(decision === 'Accepted');
                if (decision === 'Accepted') window.close();
            };
            const onAck = event => {
                const ack = event.data;
                if (this.preparedItems !== prepared || location.href !== context || window.opener !== opener
                    || event.source !== opener || event.origin !== origin || ack?.type !== 'clay-select-ack'
                    || ack.requestId !== requestId || ack.revision !== message.revision || ack.receipt !== message.receipt) return;
                finish(ack.decision);
            };
            const timeout = window.setTimeout(() => finish('Unavailable'), 15000);
            window.addEventListener('message', onAck);
            try { opener.postMessage(message, origin); }
            catch { finish('Unavailable'); }
        }).finally(() => { prepared.sending = null; });
        return prepared.sending;
    },
    finish(value) {
        if (value === null) {
            window.close();
            return true;
        }
        if (this.address !== location.href || this.owner !== window.opener) return false;
        try {
            const owner = window.opener;
            if (!owner || owner.closed || owner.location.origin !== location.origin ||
                !document.referrer || new URL(document.referrer).origin !== location.origin) return false;
            const read = key => document.cookie.split('; ').find(x => x.startsWith(key + '='))?.slice(key.length + 1);
            if (read('DlgRez') !== '0') return false;
            const encoded = escape(value);
            if (encoded.length > 4000) return false;
            document.cookie = 'RetVal=' + encoded + ';path=/;SameSite=Strict';
            if (read('RetVal') !== encoded) return false;
            document.cookie = 'ParentAction=0;path=/;SameSite=Strict';
            if (read('ParentAction') !== '0') return false;
            document.cookie = 'DlgRez=1;path=/;SameSite=Strict';
            if (read('DlgRez') !== '1') return false;
            window.returnValue = value;
            window.close();
            return true;
        } catch { return false; }
    }
};

const budgetLineKeys = new Map(Array.from(new URLSearchParams(location.search), ([k,v]) => [k.toLowerCase(),v]));
if (["1","2","3"].includes(budgetLineKeys.get("return")) &&
    !["requestid","callbackurl","mvc"].some(key => budgetLineKeys.has(key)))
    window.budgetLineWindow.acquire();
