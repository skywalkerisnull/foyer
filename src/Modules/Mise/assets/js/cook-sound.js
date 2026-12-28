// The cook screens' shared sound and screen (Call 15): window.miseCook.chime() plays three short beeps (and buzzes a
// phone that can), and window.miseCook.keepAwake() holds a screen wake lock while the page is visible. Used by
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

  // The browser releases the lock when the page is hidden ("release" clears it here), so a caller asks again on
  // visibilitychange.
  var wakeLock = null;
  function keepAwake() {
    if ("wakeLock" in navigator && !wakeLock) {
      navigator.wakeLock.request("screen").then(function (l) { wakeLock = l; l.addEventListener("release", function () { wakeLock = null; }); }).catch(function () {});
    }
  }

  window.miseCook = { chime: chime, keepAwake: keepAwake, rings: rings, every: every, use: function (w) { said = w; } };
})();
