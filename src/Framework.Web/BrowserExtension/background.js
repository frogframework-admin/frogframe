// Keeps one document for a few minutes and opens the WhatsApp Web chat it is meant for. It sends nothing and reads no chats.
'use strict';

const WHATSAPP = 'https://web.whatsapp.com/';
const FROGFRAME = '__ORIGIN__/';
const KEEP = 5 * 60 * 1000;

chrome.runtime.onMessage.addListener((m, sender, reply) => {
  const from = sender.id === chrome.runtime.id && sender.tab ? sender.url || '' : '';
  let work = null;
  if (m.type === 'send' && from.startsWith(FROGFRAME)) work = open(m);
  else if (from.startsWith(WHATSAPP)) {
    if (m.type === 'take') work = take(sender.tab.id);
    if (m.type === 'done') work = chrome.storage.session.remove('job');
  }
  if (!work) return false;
  work.then((r) => reply(r === undefined ? { ok: true } : r), (e) => reply({ ok: false, error: String(e) }));
  return true;
});

async function open(m) {
  if (!/^\d{8,15}$/.test(m.phone) || typeof m.pdf !== 'string' || !m.pdf.startsWith('JVBERi') || m.pdf.length > 9_000_000) throw new Error('invalid');
  const job = {
    phone: m.phone, pdf: m.pdf, text: String(m.text || '').slice(0, 1000), title: String(m.title || '').slice(0, 80), party: String(m.party || '').slice(0, 120),
    file: String(m.file || 'dokumen.pdf').replace(/[^\p{L}\p{N}._-]/gu, '-').slice(0, 120), ui: m.ui === 'en' ? 'en' : 'id', until: Date.now() + KEEP,
  };
  // WhatsApp Web works in one tab only, so an open one is used again.
  const [tab] = await chrome.tabs.query({ url: WHATSAPP + '*' });
  const target = tab || await chrome.tabs.create({ url: 'about:blank' });
  await chrome.storage.session.set({ job: { ...job, tab: target.id } });
  await chrome.tabs.update(target.id, { url: `${WHATSAPP}send?phone=${job.phone}`, active: true });
  await chrome.windows.update(target.windowId, { focused: true });
}

async function take(tab) {
  const { job } = await chrome.storage.session.get('job');
  if (!job || job.tab !== tab) return null;
  if (job.until < Date.now()) { await chrome.storage.session.remove('job'); return null; }
  return job;
}
