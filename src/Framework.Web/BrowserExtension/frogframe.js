// Runs on FrogFrame pages: passes the message of the form "Send with WhatsApp" on to the extension.
'use strict';

window.addEventListener('message', async (e) => {
  if (e.source !== window || e.origin !== location.origin || !e.data || e.data.ff !== 'whatsapp') return;
  const reply = (data) => window.postMessage({ ff: 'whatsapp-reply', id: e.data.id, ...data }, location.origin);
  try {
    if (e.data.type === 'ping') return reply({ version: chrome.runtime.getManifest().version });
    if (e.data.type !== 'send') return;
    const { phone, text, file, title, party, ui, pdf } = e.data;
    reply(await chrome.runtime.sendMessage({ type: 'send', phone, text, file, title, party, ui, pdf }));
  } catch {
    // The extension was updated or removed while this page was open; the page uses the way without extension.
    if (e.data.type === 'send') reply({ ok: false });
  }
});
