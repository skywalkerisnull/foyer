// The camera: asks for the picture (WHEP) through Foyer, and shows it as it comes straight from the gateway. A picture that sticks, as it does after
// the network drops for a moment, is asked for again until it moves. One that has stopped never looks as if it hadn't: it's "Live" only while new
// pictures are being drawn.
(() => {
  'use strict';
  const UNSURE = 2500, LOOK = 500, LONGEST = 15000, STILL = 30000, TWICE = 400, REFUSED = 5000;
  const LOST = 'Lost the picture. Trying again.', AWAY = 'No connection. It will carry on when there is one.';
  let stop = null;

  const watch = section => {
    const box = section.querySelector('[data-box]'), video = box.querySelector('video'), said = box.querySelector('[data-said]');
    const button = name => box.querySelector(`button[data-${name}]`);
    const left = new AbortController(), until = { signal: left.signal };
    let peer = null, session = null, over = false, asking = false, wait = 0, timer = 0, at = -1, moved = Date.now(), seen = false;
    // Paused, and with the sound off, only as they chose: a phone stops the picture, or its sound, for reasons of its own.
    let paused = false, quiet = false, turn = 0, starting = false, refused = 0;

    // What the picture is, for the styles: live, or else why not.
    const say = (words, picture) => {
      if (said.textContent !== words) said.textContent = words;
      if (box.dataset.picture !== picture) box.dataset.picture = picture;
      const live = picture === 'live';
      button('sound').hidden = button('pause').hidden = !live;
      button('go').hidden = picture !== 'paused' && picture !== 'refused';
      if (live) { button('again').hidden = true; button('sound').textContent = video.muted ? 'Turn the sound on' : 'Turn the sound off'; }
    };
    // While nobody can see the page it says nothing of the kind: a phone may stop it there, and show it again later just as it was.
    const live = () => { if (document.hidden) unsure(); else say(video.muted ? 'Live, with no sound' : 'Live', 'live'); };
    const unsure = () => { if (!paused) say('Connecting', 'wait'); };

    const hangUp = () => {
      if (session) fetch(session, { method: 'DELETE', keepalive: true }).catch(() => { });
      session = null;
      if (peer) { peer.ontrack = peer.oniceconnectionstatechange = null; peer.close(); }
      peer = null;
    };

    // The pictures drawn: some browsers' clock runs on with nothing new to show, or with only the sound.
    let drawn = 0, counting = 0;
    const count = () => {
      if (!video.requestVideoFrameCallback) return;
      const mine = ++counting, next = () => video.requestVideoFrameCallback(() => { if (mine !== counting) return; drawn++; next(); });
      next();
    };
    // None are drawn for a page that can't be seen, though it may be playing on top of the others.
    const sign = () => document.hidden || !video.requestVideoFrameCallback ? video.currentTime : drawn;

    // With sound if the browser lets it; most want a tap first.
    const play = async () => {
      if (paused || over) return;
      const mine = ++turn;
      starting = true;
      try {
        video.muted = quiet;
        try { await video.play(); } catch (e) {
          if (mine !== turn || paused || e.name !== 'NotAllowedError') return;
          video.muted = true;
          await video.play();
        }
        if (mine === turn) refused = 0;
      } catch (e) {
        // Not even without sound, as when a phone is saving its battery.
        if (mine === turn && !paused && e.name === 'NotAllowedError') { refused = Date.now(); say('Press “Start the picture” to see it.', 'refused'); }
      } finally {
        if (mine === turn) starting = false;
        button('pip').hidden = !(document.pictureInPictureEnabled && video.requestPictureInPicture) && !video.webkitSupportsPresentationMode?.('picture-in-picture');
      }
    };
    const pause = () => { paused = true; refused = 0; video.pause(); say('Paused', 'paused'); };
    const resume = () => { paused = false; refused = 0; at = -1; moved = Date.now(); unsure(); play(); };

    // Foyer didn't take the question: the sign-in has ended, as it does after an hour or so, or they may no longer look. The page, opened
    // again, signs in by itself or says so.
    const shut = answer => {
      if (over || ![401, 403].includes(answer.status)) return false;
      over = true;
      hangUp();
      location.reload();
      return true;
    };

    const gathered = p => new Promise(done => {
      if (p.iceGatheringState === 'complete') return done();
      setTimeout(done, 1500);
      p.addEventListener('icegatheringstatechange', () => { if (p.iceGatheringState === 'complete') done(); });
    });

    const ask = async () => {
      hangUp();
      // Only this house's own addresses are offered: nobody else's server is asked where this phone is.
      const mine = peer = new RTCPeerConnection({ iceServers: [] });
      for (const kind of ['video', 'audio']) mine.addTransceiver(kind, { direction: 'recvonly' });
      mine.ontrack = e => { if (e.streams[0] && video.srcObject !== e.streams[0]) { video.srcObject = e.streams[0]; at = -1; count(); play(); } };
      mine.oniceconnectionstatechange = () => { if (mine.iceConnectionState === 'failed') again(); };
      await mine.setLocalDescription(await mine.createOffer());
      await gathered(mine);
      const answer = await fetch('/feeding/camera/whep', { method: 'POST', headers: { 'Content-Type': 'application/sdp', 'HX-Request': 'true' }, body: mine.localDescription.sdp, signal: AbortSignal.timeout(15000) });
      const where = answer.headers.get('Location');
      if (over || peer !== mine) { if (where) fetch(where, { method: 'DELETE', keepalive: true }).catch(() => { }); return; }
      // Not found is Foyer's own word too: the gateway's troubles are a 502.
      if (shut(answer.status === 404 ? { status: 403 } : answer)) return;
      if (!answer.ok) throw new Error(String(answer.status));
      session = where;
      await mine.setRemoteDescription({ type: 'answer', sdp: await answer.text() });
      at = -1;
      moved = Date.now();
    };

    const again = async () => {
      if (asking || over) return;
      asking = true;
      while (!over) {
        say(!navigator.onLine ? AWAY : seen ? LOST : wait > 0 ? "The camera isn't answering. Trying again." : 'Connecting', seen || wait > 0 ? 'lost' : 'wait');
        button('again').hidden = wait === 0;
        try { await ask(); break; } catch { /* the gateway or the network */ }
        wait = Math.min(wait * 2 || 1000, LONGEST);
        await new Promise(done => { timer = setTimeout(done, wait); button('again').onclick = () => { clearTimeout(timer); done(); }; });
      }
      asking = false;
    };

    const look = () => {
      if (over || asking || !peer) return;
      if (video.srcObject && paused) { moved = Date.now(); at = -1; say('Paused', 'paused'); return; }
      if (video.srcObject && video.paused) {
        moved = Date.now();
        at = -1;
        if (!refused) say(seen ? LOST : 'Connecting', seen ? 'lost' : 'wait');
        if (!document.hidden && !starting && Date.now() - refused > REFUSED) play();
        return;
      }
      if (video.srcObject && sign() !== at && at !== -1) { moved = Date.now(); wait = 0; seen = true; at = sign(); live(); return; }
      if (at === -1 && video.srcObject) at = sign();
      const stuck = Date.now() - moved;
      if (stuck > window.feedingWait('stuck')) { wait = wait || 1000; again(); } else if (stuck > UNSURE && seen) say(LOST, 'lost');
    };
    const looking = setInterval(look, LOOK);
    video.addEventListener('pause', look, until);

    // The gateway ends a picture Foyer hasn't heard about for a while, as when they may no longer see it.
    const still = setInterval(async () => {
      const about = session;
      if (!about) return;
      try {
        const answer = await fetch(about + '/still', { method: 'POST', headers: { 'HX-Request': 'true' } });
        if (!shut(answer) && !answer.ok && session === about) again();
      } catch { /* the network: it's said again */ }
    }, STILL);

    button('go').onclick = resume;
    button('pause').onclick = pause;
    button('sound').onclick = async () => {
      quiet = !video.muted;
      video.muted = quiet;
      try { await video.play(); } catch { video.muted = true; }
      look();
      if (box.dataset.picture === 'live') live();
    };
    button('pip').onclick = async () => {
      try {
        if (document.pictureInPictureElement) await document.exitPictureInPicture();
        else if (document.pictureInPictureEnabled && video.requestPictureInPicture) { await video.requestPictureInPicture(); close(); }
        else video.webkitSetPresentationMode(video.webkitPresentationMode === 'picture-in-picture' ? 'inline' : 'picture-in-picture');
      } catch { foyer.say("This browser won't keep it on top."); }
    };
    // On a television, where the browser says there's one that will take it.
    if (video.webkitShowPlaybackTargetPicker) {
      video.addEventListener('webkitplaybacktargetavailabilitychanged', e => { button('air').hidden = e.availability !== 'available'; }, until);
      button('air').onclick = () => video.webkitShowPlaybackTargetPicker();
    }
    // The pause on a headset, or on the small picture kept on top, is theirs as much as the page's.
    const keys = (name, does) => { try { navigator.mediaSession?.setActionHandler(name, does); } catch { /* not known here */ } };
    keys('pause', pause);
    keys('play', resume);

    // Full screen. The browser's own where it has one, and otherwise, as on an iPhone, over everything else on the page. The picture stays where it is
    // in the page and goes on playing. Going back in the browser's history closes it, as a phone's back does, so it's one step of it.
    const fits = box.requestFullscreen || box.showPopover;
    let full = false, skip = false, lock = null, locking = false;
    const stayAwake = async () => {
      if (!full || lock || locking || document.hidden || !navigator.wakeLock) return;
      locking = true;
      try {
        const held = await navigator.wakeLock.request('screen');
        held.addEventListener('release', () => { if (lock === held) lock = null; });
        if (full) lock = held; else held.release().catch(() => { });
      } catch { /* a low battery: the phone decides */ }
      locking = false;
    };
    const open = async mayAsk => {
      if (full || !fits) return;
      full = true;
      section.style.minHeight = section.offsetHeight + 'px'; // what's under it stays where it is
      box.dataset.full = '';
      for (const [name, value] of [['role', 'dialog'], ['aria-modal', 'true'], ['aria-label', 'Camera, full screen']]) box.setAttribute(name, value);
      button('full').hidden = true;
      button('leave').hidden = false;
      if (!history.state?.camera) history.pushState({ ...history.state, camera: true }, '');
      stayAwake();
      try {
        if (!mayAsk || !box.requestFullscreen) throw new Error();
        await Promise.race([box.requestFullscreen({ navigationUI: 'hide' }), new Promise((_, no) => setTimeout(no, 1000))]);
        if (!full) document.exitFullscreen().catch(() => { });
      } catch {
        if (full && document.fullscreenElement !== box && box.showPopover) { box.popover = 'manual'; box.showPopover(); }
      }
      if (full) button('leave').focus({ preventScroll: true });
    };
    const leave = () => {
      if (!full) return;
      full = false;
      if (document.fullscreenElement === box) document.exitFullscreen().catch(() => { });
      if (box.popover) { if (box.matches(':popover-open')) box.hidePopover(); box.popover = null; }
      for (const name of ['data-full', 'role', 'aria-modal', 'aria-label']) box.removeAttribute(name);
      section.style.minHeight = '';
      button('leave').hidden = true;
      button('full').hidden = false;
      button('full').focus({ preventScroll: true });
      lock?.release().catch(() => { });
      lock = null;
    };
    const close = () => {
      if (!full) return;
      leave();
      if (history.state?.camera) { skip = true; history.back(); }
    };
    button('full').hidden = !fits;
    button('full').onclick = () => open(true);
    button('leave').onclick = close;
    let pressed = 0;
    video.addEventListener('click', e => {
      if (e.timeStamp - pressed > TWICE) { pressed = e.timeStamp; return; }
      pressed = 0;
      if (full) close(); else open(true);
    }, until);
    document.addEventListener('fullscreenchange', () => { if (full && !box.popover && document.fullscreenElement !== box) close(); }, until);
    document.addEventListener('keydown', e => {
      if (!full) return;
      if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); close(); }
      if (e.key !== 'Tab') return;
      // Round its own buttons: the page under it can't be seen.
      const all = [...box.querySelectorAll('button:not([hidden])')], to = all.indexOf(document.activeElement) + (e.shiftKey ? -1 : 1);
      e.preventDefault();
      all.at(to % all.length).focus();
    }, { capture: true, ...until });
    // Ahead of htmx, which would fetch the page again and lose the picture.
    window.addEventListener('popstate', e => {
      if (skip) { skip = false; e.stopImmediatePropagation(); } else if (full) { e.stopImmediatePropagation(); leave(); }
      else if (e.state?.camera) { e.stopImmediatePropagation(); open(false); }
    }, { capture: true, ...until });

    window.addEventListener('online', () => { if (!asking) again(); }, until);
    window.addEventListener('offline', () => say(AWAY, 'lost'), until);
    document.addEventListener('visibilitychange', () => {
      at = -1;
      moved = Date.now();
      if (box.dataset.picture === 'live') unsure();
      if (document.hidden) return;
      refused = 0;
      look();
      stayAwake();
    }, until);
    again();
    // Opened again where it was full, as after signing in again.
    if (history.state?.camera) open(false);
    return () => {
      over = true;
      left.abort();
      clearInterval(looking);
      clearInterval(still);
      clearTimeout(timer);
      counting++;
      unsure();
      keys('pause', null);
      keys('play', null);
      leave();
      hangUp();
    };
  };

  foyer.onPage(() => {
    stop?.();
    const section = document.querySelector('[data-camera]');
    stop = section ? watch(section) : null;
  });
  window.addEventListener('pagehide', () => { stop?.(); stop = null; });
  window.addEventListener('pageshow', e => { const section = e.persisted && document.querySelector('[data-camera]'); if (section) stop = watch(section); });
})();
