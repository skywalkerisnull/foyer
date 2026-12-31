// Photos of a recipe and its steps (ADR-0015). Without this they're plain forms with a button. With it:
// - A photo goes as soon as it's chosen, made smaller on the phone first, which also leaves behind where it was taken. Foyer does both again
//   whatever comes, so one that can't be done here (a kind this browser can't open) is sent as it is.
// - It says it's going, and can't be sent twice.
// - Adding one needs a connection, and says so. Nothing is kept to send later.
// - One that can't be loaded (no connection, or somebody removed it) is hidden with its box ([data-photo-box]), never shown broken.
(function () {
  'use strict';

  function say(words) { if (window.foyer && window.foyer.say) window.foyer.say(words); }

  async function smaller(file, side) {
    var picture = await createImageBitmap(file, { imageOrientation: 'from-image' });
    try {
      var scale = Math.min(1, side / Math.max(picture.width, picture.height));
      var canvas = document.createElement('canvas');
      canvas.width = Math.max(1, Math.round(picture.width * scale));
      canvas.height = Math.max(1, Math.round(picture.height * scale));
      var draw = canvas.getContext('2d');
      draw.fillStyle = 'white';
      draw.fillRect(0, 0, canvas.width, canvas.height);
      draw.drawImage(picture, 0, 0, canvas.width, canvas.height);
      var made = await new Promise(function (done) { canvas.toBlob(done, 'image/jpeg', 0.9); });
      return made ? new File([made], 'photo.jpg', { type: 'image/jpeg' }) : file;
    } finally {
      picture.close();
    }
  }

  document.addEventListener('change', async function (event) {
    var input = event.target;
    if (!(input instanceof HTMLInputElement) || input.type !== 'file' || !input.files.length) return;
    var box = input.closest('[data-photo-form], [data-step-photos]');
    if (!box) return;
    if (!navigator.onLine) {
      input.value = '';
      say('Adding a photo needs a connection.');
      return;
    }
    if (box.classList.contains('is-busy')) return;
    box.classList.add('is-busy');
    try {
      var made = await smaller(input.files[0], Number(box.dataset.photoSide) || 1600);
      var files = new DataTransfer();
      files.items.add(made);
      input.files = files.files;
    } catch {
      // Foyer has a look at it, and says so if it can't read it either.
    }
    if (!box.isConnected) return;
    // In the editor it goes with the rest of the form, which answers with the steps drawn again.
    var send = box.querySelector('.photo-send');
    if (send) send.click(); else box.requestSubmit();
  });

  // Not twice: a second press while it's on its way does nothing.
  document.addEventListener('submit', function (event) {
    var form = event.target;
    if (!(form instanceof HTMLFormElement) || !form.matches('[data-photo-form]')) return;
    var stop = form.dataset.sending === 'true';
    if (!stop && !navigator.onLine) {
      stop = true;
      form.classList.remove('is-busy');
      say('Adding a photo needs a connection.');
    }
    if (stop) {
      event.preventDefault();
      event.stopImmediatePropagation();
      return;
    }
    form.dataset.sending = 'true';
    form.classList.add('is-busy');
  }, true);

  // It didn't go, or was answered some other way: it can be tried again. The same photo keeps its id, so it's kept once.
  document.addEventListener('htmx:afterRequest', function (event) {
    var from = event.detail.elt;
    var box = from instanceof Element && from.closest('[data-photo-form], [data-step-photos]');
    if (!box || event.detail.successful) return;
    delete box.dataset.sending;
    box.classList.remove('is-busy');
    box.querySelectorAll('input[type=file]').forEach(function (input) { input.value = ''; });
  });

  // Back to a page the browser kept as it was left.
  window.addEventListener('pageshow', function (event) {
    if (!event.persisted) return;
    document.querySelectorAll('[data-photo-form], [data-step-photos]').forEach(function (box) {
      delete box.dataset.sending;
      box.classList.remove('is-busy');
    });
  });

  // In cook mode the page stays: only the sheet closes.
  document.addEventListener('mise-photo-kept', function () {
    var sheet = document.getElementById('photo-panel');
    if (sheet && sheet.open) sheet.close();
    say('Photo added.');
  });

  document.addEventListener('click', function (event) {
    var link = event.target instanceof Element ? event.target.closest('[data-add-photo]') : null;
    if (!link || navigator.onLine) return;
    event.preventDefault();
    event.stopPropagation();
    say('Adding a photo needs a connection.');
  }, true);

  function shown(picture, can) {
    var box = picture.closest('[data-photo-box]');
    if (box) box.hidden = !can;
    var gone = box && box.nextElementSibling;
    if (gone && gone.matches('.photo-gone')) gone.hidden = can;
  }
  function isPhoto(target) { return target instanceof HTMLImageElement && target.hasAttribute('data-photo'); }
  document.addEventListener('error', function (event) { if (isPhoto(event.target)) shown(event.target, false); }, true);
  document.addEventListener('load', function (event) { if (isPhoto(event.target)) shown(event.target, true); }, true);

  // One that failed before this was listening is asked for once more, and heard this time.
  function again(all) {
    document.querySelectorAll('img[data-photo]').forEach(function (picture) {
      var box = picture.closest('[data-photo-box]');
      if (all ? box && box.hidden : picture.complete && !picture.naturalWidth && picture.currentSrc) picture.src = picture.src;
    });
  }
  again(false);
  // A box that's hidden loads nothing lazily.
  window.addEventListener('online', function () {
    document.querySelectorAll('[data-photo-box][hidden] img[data-photo]').forEach(function (picture) { picture.loading = 'eager'; });
    again(true);
  });
})();
