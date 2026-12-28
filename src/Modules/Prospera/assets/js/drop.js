// The drop area of an upload form (form[data-drop]): files dropped anywhere on its page, or chosen, are sent at once, with their
// progress and a way to stop it. Without this script the form has a file field and a button. It listens on document, because
// pages are swapped in place (pages.js).
(function () {
  'use strict';

  if (!window.FormData || !window.XMLHttpRequest || !window.DOMParser) return;

  var LARGEST = 5 * 1024 * 1024, LARGEST_REPORT = 8 * 1024 * 1024;
  var ALL = 40 * 1024 * 1024, MOST = 20;
  var TYPES = /\.(csv|ofx|qfx|qif|txt|tsv|xls)$/i, REPORT = /\.xls$/i;
  var depth = 0, sending = null;

  document.documentElement.setAttribute('data-has-drop', '');

  function form() { return document.querySelector('form[data-drop]'); }
  function part(f, name) { return f.querySelector('[data-drop-' + name + ']'); }
  // A drag of files; text and links being dragged are none of this script's business.
  function hasFiles(event) { return !!event.dataTransfer && Array.prototype.indexOf.call(event.dataTransfer.types, 'Files') >= 0; }

  function over(on) {
    var f = form();
    if (f) f.classList.toggle('is-over', on && !sending);
  }
  function say(f, text) { part(f, 'status').textContent = text; }
  function refuse(f, text) {
    var error = part(f, 'error');
    error.lastElementChild.textContent = text;
    error.hidden = false;
    say(f, text);
  }
  function rest(f) {
    sending = null;
    f.classList.remove('is-busy', 'is-over');
    part(f, 'busy').hidden = true;
    var input = f.querySelector('input[type=file]');
    input.value = '';
    input.disabled = false;
  }

  function wrong(file) {
    if (!TYPES.test(file.name)) return 'That isn’t a bank file. Use CSV, OFX or QIF.';
    if (file.size === 0) return 'The file is empty.';
    if (REPORT.test(file.name)) return file.size > LARGEST_REPORT ? 'The file is larger than 8 MB. Export a shorter period.' : '';
    if (file.size > LARGEST) return 'The file is larger than 5 MB. Export a shorter period.';
    return '';
  }

  // What the refused page says, in the words the server used.
  function refusalOf(html) {
    var page = new DOMParser().parseFromString(html, 'text/html');
    var notice = page.querySelector('.notice--error');
    if (!notice) return '';
    var messages = Array.prototype.map.call(notice.querySelectorAll('li'), function (li) { return li.textContent.trim(); });
    return (messages.length ? messages.join(' ') : notice.textContent.trim());
  }

  // Where to check the files that were read, when others weren't.
  function offer(f, address) {
    var next = part(f, 'next');
    next.hidden = !address;
    if (address) next.setAttribute('href', address);
  }

  function send(f, chosen) {
    if (sending) return;
    part(f, 'error').hidden = true;
    offer(f, '');
    // One that can't be a bank file is named, and the others go on.
    var files = [], left = [];
    chosen.forEach(function (file) {
      var why = wrong(file);
      if (!why) files.push(file);
      else left.push(chosen.length === 1 ? why : file.name + ': ' + why);
    });
    var size = files.reduce(function (sum, file) { return sum + file.size; }, 0);
    if (chosen.length > MOST) left = ['Choose up to 20 files at a time.'];
    else if (size > ALL) left = ['That is more than 40 MB. A file can be up to 5 MB, and all of them together 40 MB.'];
    if (!files.length || chosen.length > MOST || size > ALL) { refuse(f, left.join(' ')); f.querySelector('input[type=file]').value = ''; return; }

    var name = files.length === 1 ? files[0].name : files.length + ' files';
    var data = new FormData(f);
    data.delete('content');
    files.forEach(function (file) { data.append('content', file, file.name); });
    var xhr = new XMLHttpRequest(), bar = f.querySelector('progress'), step = part(f, 'step'), cancel = part(f, 'cancel');
    sending = xhr;
    f.classList.add('is-busy');
    f.classList.remove('is-over');
    f.querySelector('input[type=file]').disabled = true;
    part(f, 'busy').hidden = false;
    part(f, 'name').textContent = name;
    bar.value = 0;
    cancel.hidden = false;
    step.textContent = 'Uploading';
    say(f, 'Uploading ' + name);

    xhr.upload.addEventListener('progress', function (event) {
      // The page was left meanwhile.
      if (!f.isConnected) { xhr.abort(); return; }
      if (event.lengthComputable) bar.value = Math.round(100 * event.loaded / event.total);
    });
    xhr.upload.addEventListener('load', function () {
      // It has all gone: stopping now could not take it back.
      bar.removeAttribute('value');
      cancel.hidden = true;
      step.textContent = files.length === 1 ? 'Reading it' : 'Reading them';
      say(f, 'Reading ' + name);
    });
    xhr.addEventListener('load', function () {
      var to = new URL(xhr.responseURL || location.href);
      // Several shares reports and no bank file go to the import page itself, which lists them.
      if (xhr.status === 200 && (/^\/prospera\/import\/((shares\/)?[0-9a-f-]{36}|together)$/.test(to.pathname) || (to.pathname === '/prospera/import' && !to.searchParams.has('too_large')))) {
        if (left.length && f.isConnected) { rest(f); refuse(f, left.join(' ')); offer(f, to.pathname); return; }
        if (f.isConnected) location.assign(to.pathname);
        else sending = null;
        return;
      }
      var message = to.searchParams.has('too_large') ? 'That is more than 40 MB. A file can be up to 5 MB, and all of them together 40 MB.' : refusalOf(xhr.responseText);
      var read = new DOMParser().parseFromString(xhr.responseText, 'text/html').querySelector('[data-drop-next]:not([hidden])');
      rest(f);
      refuse(f, left.concat(message || 'The files didn’t upload. Reload the page and try again.').join(' '));
      if (read) offer(f, read.getAttribute('href'));
    });
    xhr.addEventListener('error', function () { rest(f); refuse(f, 'The file didn’t upload. Check your connection, or reload the page, and try again.'); });
    xhr.addEventListener('abort', function () { rest(f); say(f, 'Upload cancelled.'); });
    xhr.open('POST', f.action);
    xhr.send(data);
  }

  function dropped(f, transfer) {
    if (sending) return;
    part(f, 'error').hidden = true;
    var items = transfer.items || [];
    for (var i = 0; i < items.length; i++) {
      var entry = items[i].webkitGetAsEntry && items[i].webkitGetAsEntry();
      if (entry && entry.isDirectory) { refuse(f, 'That’s a folder. Choose the files in it.'); return; }
    }
    if (transfer.files.length) send(f, Array.prototype.slice.call(transfer.files));
  }

  document.addEventListener('dragenter', function (event) {
    if (!form() || !hasFiles(event)) return;
    event.preventDefault();
    // Entering a child enters its parent's child before leaving the parent: counted, so it doesn't flicker.
    depth++;
    over(true);
  });
  document.addEventListener('dragover', function (event) {
    if (!form() || !hasFiles(event)) return;
    event.preventDefault();
    event.dataTransfer.dropEffect = sending ? 'none' : 'copy';
  });
  document.addEventListener('dragleave', function (event) {
    if (!form() || !hasFiles(event)) return;
    depth = Math.max(0, depth - 1);
    if (depth === 0) over(false);
  });
  document.addEventListener('dragend', function () { depth = 0; over(false); });
  document.addEventListener('drop', function (event) {
    var f = form();
    if (!f || !hasFiles(event)) return;
    // Wherever it lands: otherwise the browser opens the file in place of the page.
    event.preventDefault();
    depth = 0;
    over(false);
    dropped(f, event.dataTransfer);
  });

  document.addEventListener('change', function (event) {
    var input = event.target;
    var f = input instanceof HTMLInputElement && input.type === 'file' ? input.closest('form[data-drop]') : null;
    if (f && input.files.length) send(f, Array.prototype.slice.call(input.files));
  });
  document.addEventListener('click', function (event) {
    if (sending && event.target instanceof Element && event.target.closest('[data-drop-cancel]')) sending.abort();
  });
  // Coming back to a page the browser kept, nothing is under way any more.
  window.addEventListener('pageshow', function (event) {
    var f = form();
    if (event.persisted && f) rest(f);
  });
})();
