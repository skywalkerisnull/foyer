// The one script on the pages for signing in and for an account (Accounts/StrictPages). It asks the browser for a passkey, puts the answer in the form and sends that. It writes nothing into the page.
'use strict';

const toBytes = (text) => Uint8Array.from(atob(text.replace(/-/g, '+').replace(/_/g, '/')), (c) => c.charCodeAt(0));
const toText = (bytes) => btoa(String.fromCharCode(...new Uint8Array(bytes))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
const withIds = (list) => (list ?? []).map((one) => ({ ...one, id: toBytes(one.id) }));

// Browsers have their own way of reading and writing these, and some password managers' stand-ins don't.
function asked(does, said) {
  const all = { ...said, challenge: toBytes(said.challenge) };
  if (does === 'get') return { ...all, allowCredentials: withIds(said.allowCredentials) };
  return { ...all, user: { ...said.user, id: toBytes(said.user.id) }, excludeCredentials: withIds(said.excludeCredentials) };
}

function answered(made) {
  const from = made.response, response = { clientDataJSON: toText(from.clientDataJSON) };
  if (from.attestationObject) {
    response.attestationObject = toText(from.attestationObject);
    response.transports = from.getTransports?.() ?? [];
  } else {
    response.authenticatorData = toText(from.authenticatorData);
    response.signature = toText(from.signature);
    if (from.userHandle) response.userHandle = toText(from.userHandle);
  }
  return JSON.stringify({ id: made.id, rawId: toText(made.rawId), type: made.type, authenticatorAttachment: made.authenticatorAttachment ?? undefined, clientExtensionResults: made.getClientExtensionResults?.() ?? {}, response });
}

const says = (form, which) => { for (const one of form.querySelectorAll('[data-says]')) one.hidden = one.dataset.says !== which; };

async function begin(form) {
  const { passkey: does, from, options, with: first } = form.dataset;
  if (!window.PublicKeyCredential) return says(form, 'cannot');
  says(form, null);
  form.setAttribute('aria-busy', 'true');
  try {
    let said = options;
    if (from) {
      const got = await fetch(from, { method: 'POST', body: new FormData(form), credentials: 'same-origin' });
      if (!got.ok) throw new Error('not asked');
      said = await got.text();
    }
    const publicKey = asked(does, JSON.parse(said));
    if (first) publicKey.hints = [first];
    form.elements.answer.value = answered(await navigator.credentials[does]({ publicKey }));
    form.submit();
  } catch (why) {
    // Stopped by them, taking too long and having none are all the same to a page, so that it can't find out which.
    form.removeAttribute('aria-busy');
    says(form, does === 'create' && why?.name === 'InvalidStateError' ? 'has' : 'stopped');
  }
}

document.addEventListener('submit', (event) => {
  const form = event.target;
  if (!form.dataset.passkey) return;
  event.preventDefault();
  if (form.getAttribute('aria-busy') !== 'true') begin(form);
});

document.addEventListener('click', (event) => { if (event.target.closest('[data-print]')) window.print(); });

// Come back to with the browser's own button, it's as it was when it was left.
window.addEventListener('pageshow', (event) => {
  if (event.persisted) for (const form of document.querySelectorAll('[aria-busy]')) form.removeAttribute('aria-busy');
});

// An iPad says it's a Mac. Foyer then draws the page for a tablet.
if (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1 && !/(^|; )foyer\.tablet=/.test(document.cookie)) {
  document.cookie = 'foyer.tablet=1; path=/; max-age=34560000; secure; samesite=lax';
  if (/(^|; )foyer\.tablet=/.test(document.cookie)) location.reload();
}
