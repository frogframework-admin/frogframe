// Runs on WhatsApp Web: puts the PDF and the text of FrogFrame in the chat that was opened for it. The user presses "send".
'use strict';

(async () => {
  const job = await chrome.runtime.sendMessage({ type: 'take' }).catch(() => null);
  if (!job) return;

  const T = job.ui === 'en' ? {
    wait: 'Waiting for the chat to open…', attaching: 'Attaching the PDF…', ready: 'Check the receiver and the PDF, then press send.',
    text: 'The PDF is attached. Copy the message and paste it as the caption.', failed: 'The PDF could not be attached. Download it and drag it into the chat.',
    slow: 'The chat did not open. Is the number on WhatsApp? Open the right chat, then press the button.',
    touched: 'You used WhatsApp in the meantime. Open the right chat, then press the button.',
    here: 'Attach to this chat', copy: 'Copy message', copied: 'Copied', download: 'Download PDF', close: 'Close',
  } : {
    wait: 'Menunggu chat terbuka…', attaching: 'Melampirkan PDF…', ready: 'Periksa penerima dan PDF-nya, lalu tekan kirim.',
    text: 'PDF sudah terlampir. Salin pesannya, lalu tempel sebagai keterangan.', failed: 'PDF tidak bisa dilampirkan. Unduh filenya, lalu tarik ke chat.',
    slow: 'Chat tidak terbuka. Apakah nomornya terdaftar di WhatsApp? Buka chat yang benar, lalu klik tombolnya.',
    touched: 'Anda memakai WhatsApp sebelum PDF terlampir. Buka chat yang benar, lalu klik tombolnya.',
    here: 'Lampirkan ke chat ini', copy: 'Salin pesan', copied: 'Tersalin', download: 'Unduh PDF', close: 'Tutup',
  };
  const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
  const pdf = new File([Uint8Array.from(atob(job.pdf), (c) => c.charCodeAt(0))], job.file, { type: 'application/pdf' });

  // ---------- small panel in the corner ----------
  const host = document.createElement('div');
  host.id = 'frogframe-whatsapp';
  const panel = host.attachShadow({ mode: 'closed' });
  Object.assign(host.style, { position: 'fixed', right: '16px', top: '16px', zIndex: '2147483647', width: '300px', padding: '12px 14px', borderRadius: '10px', background: '#fff', color: '#1f2937', boxShadow: '0 6px 24px rgba(0,0,0,.25)', font: '13px/1.45 system-ui, sans-serif' });
  const el = (tag, text, style) => Object.assign(document.createElement(tag), { textContent: text, style: style || '' });
  let closeTimer = 0;
  function show(message, ...buttons) {
    clearTimeout(closeTimer);
    const row = el('div', '', 'display:flex;flex-wrap:wrap;gap:6px;margin-top:8px');
    for (const [label, action] of buttons) {
      const b = el('button', label, 'font:inherit;padding:4px 10px;border:1px solid #cbd5e1;border-radius:6px;background:#f8fafc;color:inherit;cursor:pointer');
      b.addEventListener('click', () => action(b));
      row.append(b);
    }
    panel.replaceChildren(el('div', job.title, 'font-weight:600'), el('div', `${job.party} · +${job.phone}`, 'color:#64748b;margin-bottom:6px'), el('div', message), row);
    host.dataset.state = message;
    if (!host.isConnected) document.documentElement.append(host);
  }
  const close = [T.close, () => { finish(); host.remove(); }];
  const download = [T.download, () => { const a = el('a', ''); a.href = URL.createObjectURL(pdf); a.download = job.file; a.click(); }];
  const copy = [T.copy, async (b) => { await navigator.clipboard.writeText(job.text); b.textContent = T.copied; }];
  const here = [T.here, () => { const box = composer(); if (box) fill(box); }];
  const finish = () => chrome.runtime.sendMessage({ type: 'done' }).catch(() => { });

  // ---------- the page of WhatsApp ----------
  const boxes = () => [...document.querySelectorAll('[contenteditable="true"]')].filter((x) => x.offsetParent !== null);
  const composer = () => boxes().find((x) => x.closest('footer'));
  const names = () => (document.body.innerText.split(job.file).length - 1);
  const letters = (s) => s.replace(/\s+/g, '');

  function transfer(file, text) {
    const d = new DataTransfer();
    if (file) d.items.add(file);
    if (text) d.setData('text/plain', text);
    return d;
  }
  const paste = (box, data) => { box.focus(); box.dispatchEvent(new ClipboardEvent('paste', { clipboardData: data, bubbles: true, cancelable: true, composed: true })); };

  async function drop(box) {
    const target = document.querySelector('#main') || box;
    const fire = (at, type) => at.dispatchEvent(new DragEvent(type, { dataTransfer: transfer(pdf), bubbles: true, cancelable: true, composed: true }));
    fire(target, 'dragenter'); fire(target, 'dragover');
    await sleep(300); // WhatsApp shows its own drop area first
    const r = target.getBoundingClientRect();
    const at = document.elementFromPoint(r.left + r.width / 2, r.top + r.height / 2) || target;
    fire(at, 'dragover'); fire(at, 'drop');
  }

  // Attached = the file name appears once more, or the preview with its own text box is open.
  async function attached(before, known) {
    for (let i = 0; i < 16; i++) {
      await sleep(250);
      if (names() > before || boxes().some((x) => !known.has(x) && !x.closest('footer'))) return true;
    }
    return false;
  }

  async function write(box) {
    if (!job.text || !box) return !job.text;
    const has = () => letters(box.innerText).includes(letters(job.text).slice(0, 40));
    if (has()) return true;
    paste(box, transfer(null, job.text));
    for (let i = 0; i < 6; i++) { await sleep(150); if (has()) return true; }
    if (letters(box.innerText)) return false; // something else is there: leave it to the user
    box.focus();
    document.execCommand('insertText', false, job.text);
    await sleep(300);
    return has();
  }

  let busy = false;
  async function fill(box) {
    if (busy) return;
    busy = true; stop();
    show(T.attaching);
    const before = names(), known = new Set(boxes());
    paste(box, transfer(pdf));
    let ok = await attached(before, known);
    if (!ok) { await drop(box); ok = await attached(before, known); }
    finish();
    if (!ok) {
      const written = await write(composer());
      return show(T.failed, download, ...(written ? [] : [copy]), close);
    }
    let caption = null;
    for (let i = 0; i < 12 && !caption; i++) { caption = boxes().find((x) => !known.has(x) && !x.closest('footer')); if (!caption) await sleep(250); }
    if (await write(caption)) { show(T.ready, close); closeTimer = setTimeout(() => host.remove(), 20000); }
    else show(T.text, copy, close);
  }

  // ---------- wait for the chat of this number ----------
  // As soon as the user clicks or types, the open chat may be another one: then only the button attaches the PDF.
  let waiting = true;
  const touched = (e) => { if (e.isTrusted && !e.composedPath().includes(host) && !(e.type === 'keydown' && ['Alt', 'Control', 'Meta', 'Shift', 'Tab'].includes(e.key))) { stop(); show(T.touched, here, download, close); } };
  function stop() { waiting = false; for (const t of ['pointerdown', 'keydown']) window.removeEventListener(t, touched, true); }
  for (const t of ['pointerdown', 'keydown']) window.addEventListener(t, touched, true);

  show(T.wait, close);
  const until = Date.now() + 120000;
  while (waiting && Date.now() < until) {
    const box = composer();
    if (box) { await sleep(600); if (waiting && composer()) await fill(composer()); return; }
    await sleep(300);
  }
  if (waiting) { stop(); show(T.slow, here, download, close); }
})();
