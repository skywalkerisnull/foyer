// The cook screens' shared sound and screen (Call 15): window.miseCook.chime() plays three short beeps (and buzzes a
// phone that can), and window.miseCook.keepAwake() keeps the screen on while the page is visible, unless this screen was told not to. Used by
// roast-timer.js (the start sheet's timeline) and cook-live.js (cook mode). Both fail quietly: no audio or no wake
// lock leaves the page working, just quieter. How loud, how often a done timer rings again and for how long are the screen's,
// the person's or the home's (settings): the page says so in [data-cook-sounds] (CookSounds.razor), and the offline cook with use().
// A done timer always rings at least once.
(function () {
  "use strict";

  var said = null;
  function ways() {
    var e = said ? null : document.querySelector("[data-cook-sounds]");
    return said || (e ? { alarmEvery: e.getAttribute("data-every"), alarmFor: e.getAttribute("data-for"), loud: e.getAttribute("data-loud") } : {});
  }
  function seconds(value, usual) { return (Number(value) > 0 ? Number(value) : usual) * 1000; }
  function every() { return seconds(ways().alarmEvery, 10); }
  // Whether a timer that ended at end, and last rang at last (nothing if it hasn't), rings now.
  function rings(end, last, now) { return now - end <= seconds(ways().alarmFor, 120) && (!last || now - last >= every()); }
  var LOUD = { quiet: 0.1, loud: 0.8 };

  function chime() {
    try {
      var gain = LOUD[ways().loud] || 0.25;
      var ctx = new (window.AudioContext || window.webkitAudioContext)();
      [0, 0.35, 0.7].forEach(function (t) {
        var o = ctx.createOscillator(), g = ctx.createGain();
        o.frequency.value = 880;
        g.gain.setValueAtTime(gain, ctx.currentTime + t);
        g.gain.exponentialRampToValueAtTime(0.001, ctx.currentTime + t + 0.3);
        o.connect(g); g.connect(ctx.destination);
        o.start(ctx.currentTime + t); o.stop(ctx.currentTime + t + 0.3);
      });
    } catch (e) { /* no audio: the screen still updates */ }
    if (navigator.vibrate) navigator.vibrate([300, 150, 300]);
  }

  // ---- Keeping the screen on ----
  // [data-screen-on] (CookScreen.razor, and the offline cook) is lit when the screen is meant to stay on, drawn so from the start: it mustn't
  // flicker as pages come and go. Pressing it is this screen's own choice, in the cookie its setting reads; until then it goes by the
  // person's or the home's. A phone may refuse unless it's asked by a tap, so while it should be on and isn't, the next tap anywhere asks
  // again; refused then too (Low Power Mode), it goes out, and stays so until the phone agrees.
  // The browser lets go when the page is hidden, so a caller asks again on visibilitychange.
  var COOKIE = "mise-screen-on", wakeLock = null, asking = null, wanted = false;
  var can = "wakeLock" in navigator;
  function chosen() {
    var own = /(?:^|; )mise-screen-on=(true|false)/.exec(document.cookie);
    if (own) return own[1] === "true";
    var e = document.querySelector("[data-screen-stays]");
    return said ? said.screenOn !== false : !e || e.getAttribute("data-screen-stays") !== "false";
  }
  var REFUSED = "mise.screen-refused";
  function refused(is) {
    try {
      if (is === undefined) return sessionStorage.getItem(REFUSED) === "yes";
      if (is) sessionStorage.setItem(REFUSED, "yes"); else sessionStorage.removeItem(REFUSED);
    } catch (e) { /* nothing kept here: it's shown as chosen */ }
    return !!is;
  }
  function lit() { return chosen() && !refused(); }
  function showScreen() {
    document.querySelectorAll("[data-screen-on]").forEach(function (b) {
      b.hidden = !can;
      b.setAttribute("aria-pressed", String(lit()));
    });
  }
  function letGo() {
    var held = wakeLock;
    wakeLock = null;
    if (held) held.release().catch(function () {});
    showScreen();
  }
  // Whether it's on, once the browser has said. Only a refusal of a tap counts as one.
  function ask(tapped) {
    if (wakeLock || !can) return Promise.resolve(!!wakeLock);
    if (asking) return tapped ? asking.then(function (held) { return held || ask(true); }) : asking;
    return asking = navigator.wakeLock.request("screen").then(function (l) {
      wakeLock = l;
      refused(false);
      l.addEventListener("release", function () { if (wakeLock === l) wakeLock = null; });
      if (!chosen()) letGo(); // turned off while it was being asked for
    }).catch(function () { if (tapped) refused(true); }).then(function () { asking = null; showScreen(); return !!wakeLock; });
  }
  function keepAwake() {
    wanted = true;
    if (chosen()) ask(); else showScreen();
  }
  function tell(text) { if (window.foyer && window.foyer.say) window.foyer.say(text); }

  document.addEventListener("click", function (event) {
    var b = event.target.closest && event.target.closest("[data-screen-on]");
    if (!b) { if (wanted && !wakeLock && chosen()) ask(true); return; }
    var on = !lit();
    document.cookie = COOKIE + "=" + on + "; path=/; max-age=31536000; samesite=lax" + (location.protocol === "https:" ? "; secure" : "");
    wanted = true;
    if (!on) { letGo(); tell("The screen can turn off by itself."); return; }
    ask(true).then(function (held) { tell(held ? "The screen stays on while you cook." : "This device won't keep its screen on. Low battery or Low Power Mode can stop it."); });
  });
  document.addEventListener("htmx:afterSwap", showScreen);
  document.addEventListener("DOMContentLoaded", showScreen);

  // A timer's ring (TimerRing.razor) empties as its time goes: left seconds of [data-ring].
  function empty(el, left) {
    var ring = el.querySelector("[data-ring]"), full = ring && Number(ring.getAttribute("data-ring"));
    if (full > 0) ring.setAttribute("stroke-dasharray", (Math.min(1, Math.max(0, left / full)) * 100).toFixed(2) + " 100");
  }

  window.miseCook = { empty: empty, chime: chime, keepAwake: keepAwake, showScreen: showScreen, rings: rings, every: every, use: function (w) { said = w; } };
})();
