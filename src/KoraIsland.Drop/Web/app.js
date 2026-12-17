(() => {
  const $ = id => document.getElementById(id);
  const status = $('status');
  async function api(path, options = {}) {
    const headers = new Headers(options.headers || {});
    headers.set('X-Kora', '1');
    return fetch(path, { ...options, headers, credentials: 'same-origin' });
  }
  function size(n) { return n < 1024 ? `${n} B` : n < 1048576 ? `${(n / 1024).toFixed(0)} KB` : `${(n / 1048576).toFixed(1)} MB`; }
  async function refresh() {
    try {
      const r = await api('/api/state');
      if (r.status === 401) { status.textContent = 'This phone is no longer paired. Ask Kora to connect it again.'; return; }
      if (!r.ok) throw new Error('unavailable');
      const state = await r.json();
      $('subtitle').textContent = `Connected to ${state.pc}`;
      status.textContent = `This phone is paired as ${state.device}.`;
      const host = $('offers'); host.replaceChildren();
      const entries = [...state.offers.map(x => ({ ...x, kind: 'file' })), ...state.texts.map(x => ({ ...x, kind: 'text' }))];
      if (!entries.length) { const p = document.createElement('p'); p.className = 'muted'; p.textContent = 'Nothing from your PC yet.'; host.append(p); }
      for (const item of entries) {
        const row = document.createElement('div'); row.className = 'item';
        const label = document.createElement('span'); label.textContent = item.kind === 'file' ? `${item.name} · ${size(item.size)}` : item.text;
        const button = document.createElement('button'); button.className = 'download'; button.textContent = item.kind === 'file' ? 'Download' : 'Copy';
        button.addEventListener('click', async () => {
          if (item.kind === 'text') { try { await navigator.clipboard.writeText(item.text); button.textContent = 'Copied'; } catch { label.textContent = `${item.text} · long-press to copy`; } return; }
          const res = await api(`/api/download/${encodeURIComponent(item.id)}`);
          if (!res.ok) { button.textContent = 'Unavailable'; return; }
          const blob = await res.blob(); const url = URL.createObjectURL(blob); const a = document.createElement('a'); a.href = url; a.download = item.name; a.click(); setTimeout(() => URL.revokeObjectURL(url), 30000);
        });
        row.append(label, button); host.append(row);
      }
    } catch { status.textContent = 'Kora is not reachable right now. Check that Drop is on and both devices are on the same network.'; }
  }
  $('files').addEventListener('change', async event => {
    for (const file of event.target.files) {
      const row = document.createElement('div'); row.className = 'uploadRow';
      const line = document.createElement('p'); line.className = 'progress'; line.textContent = `Sending ${file.name}…`;
      const cancel = document.createElement('button'); cancel.className = 'cancelUpload'; cancel.textContent = 'Cancel'; row.append(line, cancel); $('uploads').prepend(row);
      try {
        const body = await new Promise((resolve, reject) => {
          const xhr = new XMLHttpRequest(); xhr.open('POST', `/api/upload?name=${encodeURIComponent(file.name)}&size=${file.size}`); xhr.setRequestHeader('X-Kora', '1');
          cancel.addEventListener('click', () => xhr.abort(), { once: true });
          xhr.upload.onprogress = e => { if (e.lengthComputable) line.textContent = `Sending ${file.name} · ${Math.floor(e.loaded / e.total * 100)}%`; };
          xhr.onload = () => xhr.status >= 200 && xhr.status < 300 ? resolve(xhr.responseText) : reject(new Error(xhr.status === 507 ? 'Not enough free space on the PC.' : 'Transfer failed.'));
          xhr.onerror = () => reject(new Error('Kora is not reachable.')); xhr.onabort = () => reject(new Error('Transfer cancelled.')); xhr.send(file);
        });
        line.textContent = `Sent ${file.name}`; refresh();
      } catch (e) { line.textContent = `${file.name}: ${e.message}`; }
      finally { cancel.disabled = true; cancel.textContent = 'Done'; }
    }
    event.target.value = '';
  });
  $('sendText').addEventListener('click', async () => {
    const text = $('text').value;
    if (!text.trim()) return;
    try { const r = await api('/api/text', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ text }) }); if (!r.ok) throw new Error('Could not send.'); $('text').value = ''; status.textContent = 'Text sent to your PC.'; }
    catch (e) { status.textContent = e.message; }
  });
  $('forget').addEventListener('click', async () => {
    try { await api('/api/forget', { method: 'POST' }); location.reload(); }
    catch { status.textContent = 'Kora is not reachable right now.'; }
  });
  refresh(); setInterval(refresh, 2500);
})();
