// Asking Lumen about a step (ADR-0012). The sheet works without this, as a page. With it:
// - "Retake" opens the camera at once, and the new photo takes the old one's place. Its input is #cook-help-camera, outside #cook-live,
//   so another cook's change while the camera is open loses nothing.
// - A photo is made smaller on the phone before it's sent to Foyer, which also leaves behind where it was taken. Foyer does both again
//   whatever comes, so one that can't be done here (a kind this browser can't open) is sent as it is.
// - A photo is sent to Foyer, and shown, as soon as it's chosen. It goes no further until "Send" is pressed.
// - With no connection the button is hidden: there's nobody to ask.
(function () {
  'use strict';
  if (!window.htmx) return;

  function camera() { return document.getElementById('cook-help-camera'); }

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
      var made = await new Promise(function (done) { canvas.toBlob(done, 'image/jpeg', 0.88); });
      return made ? new File([made], 'photo.jpg', { type: 'image/jpeg' }) : file;
    } finally {
      picture.close();
    }
  }

  document.addEventListener('change', async function (event) {
    var input = event.target;
    if (!(input instanceof HTMLInputElement) || input.type !== 'file' || !input.files.length) return;
    var form = input.closest('#cook-help-camera, #cook-help-ask');
    if (!form) return;
    form.classList.add('is-busy');
    try {
      var sized = form.closest('[data-photo-side]');
      var made = await smaller(input.files[0], Number(sized && sized.dataset.photoSide) || 1280);
      var files = new DataTransfer();
      files.items.add(made);
      input.files = files.files;
    } catch {
      // Foyer has a look at it, and says so if it can't read it either.
    }
    form.classList.remove('is-busy');
    if (form.isConnected) form.requestSubmit();
  });

  // Before htmx hears of it.
  document.addEventListener('click', function (event) {
    var button = event.target instanceof Element ? event.target.closest('#cook-help-retake') : null;
    var form = camera();
    if (!button || !form) return;
    event.preventDefault();
    event.stopPropagation();
    // The step the sheet is about: the page may have moved on since the camera's form was drawn.
    var about = button.closest('form') && button.closest('form').elements.step;
    if (about) form.elements.step.value = about.value;
    var typed = button.form && button.form.elements.text;
    form.elements.text.value = typed ? typed.value : '';
    form.elements.photo.value = '';
    form.elements.photo.click();
  }, true);

  function connection() {
    document.querySelectorAll('[data-cook-help]').forEach(function (card) { card.hidden = !navigator.onLine; });
  }
  window.addEventListener('online', connection);
  window.addEventListener('offline', connection);
  connection();

  document.addEventListener('htmx:afterSettle', function (event) {
    connection();
    var sheet = document.getElementById('cook-help');
    var target = event.detail && event.detail.elt;
    if (!sheet || !target || !(target === sheet || target.contains(sheet) || sheet.contains(target))) return;
    var last = Array.prototype.slice.call(sheet.querySelectorAll('.cook-help__asked')).pop();
    var typing = document.activeElement && document.activeElement !== document.body && sheet.contains(document.activeElement);
    if (typing) return;
    sheet.focus({ preventScroll: true });
    if (last) last.scrollIntoView({ block: 'start' });
  });
})();
