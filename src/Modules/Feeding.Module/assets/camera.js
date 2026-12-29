// The camera: asks for the picture (WHEP) through Foyer, and shows it as it comes straight from the gateway. A picture that sticks, as it does after
// the network drops for a moment, is asked for again until it moves.
(() => {
  'use strict';
  const UNSURE = 2500, LOOK = 2000, LONGEST = 15000, STILL = 30000;
  let stop = null;

  const watch = box => {
    const video = box.querySelector('video'), said = box.querySelector('[data-said]');
    const button = name => box.querySelector(`[data-${name}]`);
    let peer = null, session = null, over = false, asking = false, wait = 0, timer = 0, at = -1, moved = Date.now(), seen = false;

    const say = words => { if (said.textContent !== words) said.textContent = words; };
    const live = () => { say(video.muted ? 'Live, with no sound' : 'Live'); button('sound').hidden = !video.muted; button('again').hidden = true; };

    const hangUp = () => {
      if (session) fetch(session, { method: 'DELETE', keepalive: true }).catch(() => { });
      session = null;
      if (peer) { peer.ontrack = peer.oniceconnectionstatechange = null; peer.close(); }
      peer = null;
    };

    // With sound if the browser lets it; most want a tap first.
    const play = async () => {
      try { video.muted = false; await video.play(); } catch {
        video.muted = true;
        try { await video.play(); } catch { /* the controls are there */ }
      }
      button('pip').hidden = !(document.pictureInPictureEnabled && video.requestPictureInPicture) && !video.webkitSupportsPresentationMode?.('picture-in-picture');
    };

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
      mine.ontrack = e => { if (e.streams[0] && video.srcObject !== e.streams[0]) { video.srcObject = e.streams[0]; play(); } };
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
        say(!navigator.onLine ? 'No connection. It will carry on when there is one.' : seen ? 'Lost the picture. Trying again.' : wait > 0 ? "The camera isn't answering. Trying again." : 'Connecting');
        button('again').hidden = wait === 0;
        button('sound').hidden = true;
        try { await ask(); break; } catch { /* the gateway or the network */ }
        wait = Math.min(wait * 2 || 1000, LONGEST);
        await new Promise(done => { timer = setTimeout(done, wait); button('again').onclick = () => { clearTimeout(timer); done(); }; });
      }
      asking = false;
    };

    const look = setInterval(() => {
      if (over || asking || !peer) return;
      if (video.srcObject && video.paused) { moved = Date.now(); at = video.currentTime; if (seen) say('Paused'); return; }
      if (video.srcObject && video.currentTime !== at && at !== -1) { moved = Date.now(); wait = 0; seen = true; at = video.currentTime; live(); return; }
      if (at === -1 && video.srcObject) at = video.currentTime;
      const stuck = Date.now() - moved;
      if (stuck > window.feedingWait('stuck')) { wait = wait || 1000; again(); } else if (stuck > UNSURE && seen) say('Lost the picture. Trying again.');
    }, LOOK);

    // The gateway ends a picture Foyer hasn't heard about for a while, as when they may no longer see it.
    const still = setInterval(async () => {
      const about = session;
      if (!about) return;
      try {
        const answer = await fetch(about + '/still', { method: 'POST', headers: { 'HX-Request': 'true' } });
        if (!shut(answer) && !answer.ok && session === about) again();
      } catch { /* the network: it's said again */ }
    }, STILL);

    button('sound').onclick = async () => { video.muted = false; try { await video.play(); } catch { video.muted = true; } live(); };
    button('pip').onclick = async () => {
      try {
        if (document.pictureInPictureElement) await document.exitPictureInPicture();
        else if (document.pictureInPictureEnabled && video.requestPictureInPicture) await video.requestPictureInPicture();
        else video.webkitSetPresentationMode(video.webkitPresentationMode === 'picture-in-picture' ? 'inline' : 'picture-in-picture');
      } catch { say("This browser won't keep it on top."); }
    };
    const back = () => { if (!asking) again(); }, gone = () => say('No connection. It will carry on when there is one.');
    window.addEventListener('online', back);
    window.addEventListener('offline', gone);
    again();
    return () => {
      over = true;
      clearInterval(look);
      clearInterval(still);
      clearTimeout(timer);
      window.removeEventListener('online', back);
      window.removeEventListener('offline', gone);
      hangUp();
    };
  };

  foyer.onPage(() => {
    stop?.();
    const box = document.querySelector('[data-camera]');
    stop = box ? watch(box) : null;
  });
  window.addEventListener('pagehide', () => { stop?.(); stop = null; });
  window.addEventListener('pageshow', e => { const box = e.persisted && document.querySelector('[data-camera]'); if (box) stop = watch(box); });
})();
