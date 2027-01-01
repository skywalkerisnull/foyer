// Panels (Overlay Kind=Panel): a bottom sheet on phone, a drawer on desktop. Without JavaScript a panel is a full
// page with the dialog rendered open; this script only upgrades that.
//
// Contract (later screens rely on it):
// - A link with data-panel and hx-get="<fragment>" hx-target="#panel-host" hx-swap="innerHTML" loads a fragment
//   whose root is <dialog class="panel-dialog">. After the swap into #panel-host, the dialog opens with showModal().
// - After a swap into any target marked data-closes-panel (#plan, #places, ...), the panel closes and
//   #panel-host is emptied.
// - A panel rendered open inside #panel-host by a page (the no-JS form) becomes modal on load.
// - Clicks on [data-step] buttons inside .stepper change the sibling input[type=number] by that step, within its
//   min and max. A blank box steps from its placeholder, and a step that lands on the placeholder leaves it blank.
// - In the add-meal panel, choosing a row (input[name=pick]) updates the "Plan …" button from its data-plan, the
//   note (#t-note) from its data-note, the servings placeholder from its data-servings, and the leftovers line from
//   its data-day. Where rows are checkboxes (several can be ticked), the first ticked row drives them; with none
//   ticked the button reads its data-plan-none, with several its data-plan-many ({n} = how many). All of it is also
//   right without JS after a reload; this only saves one.
// - "Which days?" (section.bulk): while two or more rows are ticked the form is marked data-several (CSS hides the
//   day picker and shows why). With one row ticked and more than the opened day and slot ticked under it, the Plan
//   button reads its data-plan-days ("Plan {title} for {count}": "3 nights", or "5 days" when not all dinners).
//   Ticking a recipe chooses cook once or each time from its data-batchable, unless that was already chosen
//   (data-cooking-set, or the person changed it). Without JS the server renders the same after each step.
// - A click on [data-close-details] (the step timer's "Set timer") closes its <details>. Opening one step's timer
//   (details.rule-picker) closes any other that is open. Without JS the summary opens and closes it.
// - A details marked data-keep-open (by id) stays open when htmx swaps its list in again.
// - A form marked data-keep-typing (the start sheet) re-renders whole on each change. If the focused field's value
//   changed while a request was out (typing into the weight just after ticking a box), the re-rendered field gets
//   the typed value back and an input event, so nothing typed is lost and the sheet catches up.
// - A change that's refused brings the person to the reason, wherever in the swapped piece it is.
// - A data-panel link whose fragment fails to load (an error status, or no answer) follows its href instead, so the
//   page it names (the no-JS form of the panel) still opens.
(function () {
  'use strict';
  // "Pick one" groups ([data-pick-one]): ticking one unticks the rest, and one always stays ticked unless it's "or-none". First, so whatever else
  // hears the change (htmx, the sheet) sends the right ticks. Without JavaScript the server takes the one that isn't the usual.
  document.addEventListener('change', function (e) {
    // What's picked from a recipe sits under its chip ([data-made]), and is neither one of the chips nor untouched by its own groups.
    var ofWhich = function (box) { return box.closest('[data-pick-one], [data-made]'); };
    var group = e.target.type === 'checkbox' && ofWhich(e.target);
    if (!group || group.dataset.pickOne === undefined) return;
    group.querySelectorAll('input[type=checkbox]').forEach(function (box) { if (ofWhich(box) === group) box.checked = box === e.target && (e.target.checked || group.dataset.pickOne !== 'or-none'); });
  }, true);

  function panelHost() { return document.getElementById('panel-host'); }

  function closePanel() {
    var host = panelHost();
    if (!host) return;
    var dialog = host.querySelector('dialog');
    if (dialog && dialog.open) dialog.close();
    host.innerHTML = '';
  }

  function openIn(host) {
    var dialog = host && host.querySelector('dialog.panel-dialog');
    if (!dialog) return;
    if (dialog.open && !dialog.matches(':modal')) {
      // Re-opened as modal at once; the close event this queues must not remove it (see below).
      dialog.dataset.reopening = 'true';
      dialog.close();
    }
    if (!dialog.open) dialog.showModal();
  }

  document.addEventListener('htmx:afterSwap', function (event) {
    var target = event.detail && event.detail.target;
    if (!target) return;
    if (target.id === 'panel-host') {
      openIn(target);
    } else if (target.hasAttribute && target.hasAttribute('data-closes-panel')) {
      closePanel();
    }
  });

  // A closed panel that was loaded into #panel-host is removed, so its ids never linger.
  document.addEventListener('close', function (event) {
    var dialog = event.target;
    if (dialog instanceof HTMLDialogElement && dialog.dataset.reopening) {
      delete dialog.dataset.reopening;
    } else if (dialog instanceof HTMLDialogElement && dialog.parentElement && dialog.parentElement.id === 'panel-host') {
      dialog.remove();
    }
  }, true);

  document.addEventListener('click', function (event) {
    var button = event.target instanceof Element ? event.target.closest('.stepper [data-step]') : null;
    if (!button) return;
    var input = button.closest('.stepper').querySelector('input[type=number]');
    if (!input) return;
    event.preventDefault();
    var step = parseInt(button.getAttribute('data-step'), 10) || 0;
    var min = input.min === '' ? -Infinity : Number(input.min);
    var max = input.max === '' ? Infinity : Number(input.max);
    var current = Number(input.value === '' ? input.placeholder : input.value);
    if (!isFinite(current)) current = 0;
    var next = String(Math.min(max, Math.max(min, current + step)));
    // A placeholder is what a blank box works out to (servings from who's eating): landing on it leaves the box blank,
    // so a step never turns "follow who's eating" into typed servings by itself.
    input.value = input.placeholder !== '' && next === input.placeholder ? '' : next;
    input.dispatchEvent(new Event('input', { bubbles: true }));
    input.dispatchEvent(new Event('change', { bubbles: true }));
  });

  document.addEventListener('click', function (event) {
    var button = event.target instanceof Element ? event.target.closest('[data-close-details]') : null;
    if (!button) return;
    var details = button.closest('details');
    if (!details) return;
    event.preventDefault();
    details.open = false;
    var summary = details.querySelector('summary');
    if (summary) summary.focus();
  });

  document.addEventListener('toggle', function (event) {
    var details = event.target;
    if (!(details instanceof HTMLDetailsElement) || !details.open || !details.classList.contains('rule-picker')) return;
    document.querySelectorAll('details.rule-picker[open]').forEach(function (other) {
      if (other !== details) other.open = false;
    });
  }, true);

  function followPanelLink(event) {
    var link = event.detail && event.detail.elt;
    if (!(link instanceof HTMLAnchorElement) || !link.hasAttribute('data-panel') || !link.href) return;
    window.location.assign(link.href);
  }
  document.addEventListener('htmx:responseError', followPanelLink);
  document.addEventListener('htmx:sendError', followPanelLink);

  function leftoversAlert(form) {
    var alert = form.querySelector('[data-leftovers-alert] span');
    var picked = form.querySelector('input[name=pick]:checked');
    var servings = form.querySelector('input[name=servings]');
    if (!alert || !picked || !picked.dataset.day) return;
    var n = servings && servings.value !== '' ? servings.value : (servings && servings.placeholder) || '4';
    alert.textContent = picked.dataset.day + ' will cook ' + n + " more so there's enough.";
  }

  function tickedDays(form) {
    var days = [];
    form.querySelectorAll('input[name=days]').forEach(function (d) {
      if (d.type === 'hidden' || d.checked) days.push(d.value);
    });
    return days;
  }

  // The Plan button for one meal on several days; false when it isn't that (the usual text stands).
  function bulkButton(form) {
    var button = form.querySelector('[data-plan-button]');
    var ticked = form.querySelectorAll('input[name=pick]:checked');
    if (!button || !button.dataset.planDays || ticked.length !== 1 || !ticked[0].dataset.title) return false;
    var days = tickedDays(form);
    if (days.length === 0 || (days.length === 1 && days[0] === button.dataset.planOne)) return false;
    var nights = days.every(function (d) { return /:3$/.test(d); });
    var count = days.length + ' ' + (nights ? (days.length === 1 ? 'night' : 'nights') : (days.length === 1 ? 'day' : 'days'));
    button.textContent = button.dataset.planDays.replace('{title}', ticked[0].dataset.title).replace('{count}', count);
    return true;
  }

  function chooseCooking(form, row) {
    var set = form.querySelector('.bulk__cooking');
    if (!set || set.hasAttribute('data-cooking-set') || !row || !row.dataset.batchable) return;
    var radio = set.querySelector('input[name=cooking][value=' + (row.dataset.batchable === 'true' ? 'once' : 'each') + ']');
    if (radio) radio.checked = true;
  }

  document.addEventListener('change', function (event) {
    var input = event.target;
    if (!(input instanceof HTMLInputElement) || !input.form) return;
    var form = input.form;
    if (input.name === 'cooking' && event.isTrusted) {
      var cooking = form.querySelector('.bulk__cooking');
      if (cooking) cooking.setAttribute('data-cooking-set', '');
    }
    if (input.name === 'days') bulkButton(form);
    if (input.name === 'pick' && (input.checked || input.type === 'checkbox')) {
      var ticked = form.querySelectorAll('input[name=pick]:checked');
      var first = ticked.length > 0 ? ticked[0] : null;
      var button = form.querySelector('[data-plan-button]');
      if (button) {
        if (ticked.length > 1 && button.dataset.planMany) button.textContent = button.dataset.planMany.replace('{n}', String(ticked.length));
        else if (first && first.dataset.plan) button.textContent = first.dataset.plan;
        else if (!first && button.dataset.planNone) button.textContent = button.dataset.planNone;
      }
      var note = form.querySelector('#t-note');
      if (note && first && first.hasAttribute('data-note')) note.value = first.dataset.note;
      var servings = form.querySelector('input[name=servings]');
      if (servings && first && first.dataset.servings) servings.placeholder = first.dataset.servings;
      form.toggleAttribute('data-several', ticked.length > 1);
      if (ticked.length === 1) chooseCooking(form, first);
      bulkButton(form);
      leftoversAlert(form);
    } else if (input.name === 'servings') {
      leftoversAlert(form);
    }
  });

  // A details[data-keep-open] (a shopping dish's serves and freezer) stays open when its list is swapped in again.
  var keptOpen = [];
  document.addEventListener('htmx:beforeSwap', function () {
    keptOpen = Array.prototype.map.call(document.querySelectorAll('details[data-keep-open][open]'), function (el) { return el.id; });
  });
  document.addEventListener('htmx:afterSwap', function () {
    keptOpen.forEach(function (id) {
      var el = document.getElementById(id);
      if (el) el.open = true;
    });
  });

  // What's typed into a box that has its own button (a pack's weight) and not saved yet stays when something else on the list is pressed.
  var unsaved = [];
  document.addEventListener('htmx:beforeSwap', function (event) {
    var own = event.detail && event.detail.requestConfig && event.detail.requestConfig.elt;
    unsaved = Array.prototype.filter.call(document.querySelectorAll('input[data-keep-value]'), function (input) { return input.id && input.value !== input.defaultValue && input.form !== own; })
      .map(function (input) { return { id: input.id, value: input.value }; });
  });
  document.addEventListener('htmx:afterSwap', function () {
    unsaved.forEach(function (was) { var input = document.getElementById(was.id); if (input) input.value = was.value; });
    unsaved = [];
  });

  // A data-keep-typing form's text fields as its request went out, so the focused one can be compared on the answer.
  var sent = null;
  var typing = null;
  function keepTypingForm(event) {
    var form = event.detail && event.detail.elt;
    return form && form.matches && form.matches('form[data-keep-typing]') ? form : null;
  }
  document.addEventListener('htmx:beforeRequest', function (event) {
    var form = keepTypingForm(event);
    if (!form) return;
    sentAt = changes;
    sent = {};
    form.querySelectorAll('input[id]').forEach(function (input) { sent[input.id] = input.value; });
  });
  document.addEventListener('htmx:beforeSwap', function (event) {
    var form = keepTypingForm(event);
    var active = document.activeElement;
    typing = null;
    if (form && event.detail.shouldSwap) {
      // Changed again since, and that's on its way; or the bar's button is being pressed, which must still be there when it's let go.
      if (changes !== sentAt || pressing === form) {
        if (changes === sentAt) again = true;
        event.detail.shouldSwap = false;
        return;
      }
      if (active instanceof HTMLInputElement && form.contains(active) && /^(time|date)$/.test(active.type)) {
        event.detail.shouldSwap = false;
        swapAround(form, event.detail.serverResponse);
        return;
      }
    }
    if (form && sent && active instanceof HTMLInputElement && form.contains(active) &&
        Object.prototype.hasOwnProperty.call(sent, active.id) && sent[active.id] !== active.value) {
      typing = { id: active.id, value: active.value };
    }
    if (form) sent = null;
  });
  // A time is typed hours then minutes, and a new field would begin again at the hours: while it's being typed in, only what it changes is put in.
  function swapAround(form, html) {
    var next = new DOMParser().parseFromString(html, 'text/html');
    ['.start-sheet__preview', '.start-sheet__actions'].forEach(function (part) {
      var was = form.querySelector(part), now = next.querySelector(part);
      if (!was || !now) return;
      was.replaceWith(now);
      if (window.htmx) window.htmx.process(now);
    });
    delete form.dataset.failed;
    form.dataset.partly = '';
  }
  document.addEventListener('focusout', function (event) {
    var form = event.target.closest && event.target.closest('form[data-partly]');
    if (!form) return;
    delete form.dataset.partly;
    changed(form);
  });
  function changed(form) { form.dispatchEvent(new Event('change', { bubbles: true })); }
  // How many changes there have been, and as of the last request.
  var changes = 0, sentAt = 0;
  document.addEventListener('change', function (event) { if (event.target.closest('form[data-keep-typing]')) changes++; }, true);
  // Start cooking goes with what's in the form as it's pressed: an update that hasn't gone yet is let go, so it can't take its place.
  var pressing = null, again = false, starting = null;
  document.addEventListener('pointerdown', function (event) {
    var button = event.target instanceof Element && event.target.closest('form[data-keep-typing] .actionbar .btn');
    if (button) pressing = button.form || button.closest('form');
  });
  function letGo() {
    if (!pressing) return;
    // After the click it makes.
    setTimeout(function () {
      var form = pressing;
      pressing = null;
      if (again && form && form !== starting) changed(form);
      again = false;
    });
  }
  document.addEventListener('pointerup', letGo);
  document.addEventListener('pointercancel', letGo);
  document.addEventListener('htmx:confirm', function (event) {
    if (starting && keepTypingForm(event) === starting) event.preventDefault();
  });
  document.addEventListener('htmx:beforeRequest', function (event) {
    var from = event.detail.elt;
    if (event.detail.requestConfig.verb === 'post' && from.matches('form[data-keep-typing] .actionbar .btn')) starting = from.closest('form');
  });
  document.addEventListener('htmx:afterRequest', function (event) {
    if (starting && !event.detail.successful && starting.contains(event.detail.elt) && event.detail.elt !== starting) starting = null;
  });
  ['htmx:responseError', 'htmx:sendError', 'htmx:timeout'].forEach(function (name) {
    document.addEventListener(name, function (event) {
      var form = keepTypingForm(event);
      if (form) form.dataset.failed = '';
    });
  });
  // After settling, when htmx has wired up the new form, so the input event reaches its trigger.
  document.addEventListener('htmx:afterSettle', function () {
    var kept = typing;
    typing = null;
    if (!kept) return;
    var input = document.getElementById(kept.id);
    if (!(input instanceof HTMLInputElement) || input.value === kept.value) return;
    input.value = kept.value;
    input.focus();
    input.dispatchEvent(new Event('input', { bubbles: true }));
  });

  // A change refused comes back as the list or the panel it was made in, with why at its top: on a phone that's a long way from the
  // button pressed. js/foyer.js does this for whole pages. What's there whatever was sent (data-standing) isn't an answer.
  document.addEventListener('htmx:afterSettle', function (event) {
    var request = event.detail && event.detail.requestConfig, root = event.target;
    if (!request || request.verb === 'get' || event.detail.boosted || !(root instanceof Element)) return;
    var all = '.alert--error:not([data-standing]), .field__error';
    var why = [root].concat(Array.from(root.querySelectorAll(all))).find(function (el) {
      return el.matches(all) && el.textContent.trim() !== '' && el.getClientRects().length > 0;
    });
    if (!why) return;
    why.tabIndex = -1;
    why.focus({ preventScroll: true });
    requestAnimationFrame(function () { why.scrollIntoView({ block: 'center' }); });
  });

  function upgrade() { openIn(panelHost()); }
  // A page swapped in by the shell's js/foyer.js may come with its panel open, as a loaded one may.
  // What hx-trigger waits for, said here: its own filters are code in the page, which the Content-Security-Policy refuses.
  // The start sheet follows a weight as it's typed, and "mark out" each tick but not its dates.
  function tell(event, name) {
    var on = event.target.closest('[hx-trigger~="' + name + '"]');
    if (on) on.dispatchEvent(new CustomEvent(name));
  }
  document.addEventListener('input', function (event) { if (event.target.matches('#kg, [name=wkg]')) tell(event, 'weighed'); });
  document.addEventListener('change', function (event) { if (event.target.type === 'checkbox') tell(event, 'ticked'); });

  document.addEventListener('foyer:page', upgrade);
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', upgrade);
  else upgrade();
})();
