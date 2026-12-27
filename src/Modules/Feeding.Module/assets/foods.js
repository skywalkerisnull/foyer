// Finds a food by name in a long list, on the page and in the panel alike. Without this script the list is all there, by kind.
(() => {
  'use strict';
  const plain = words => words.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();
  const find = all => {
    const box = all.querySelector('.sift input'), wanted = plain(box.value.trim());
    let found = 0;
    for (const one of all.querySelectorAll('[data-name]')) {
      const is = plain(one.dataset.name).includes(wanted);
      one.hidden = !is;
      if (is) found++;
    }
    for (const kind of all.querySelectorAll('details')) {
      kind.dataset.was ??= kind.open;
      kind.hidden = !kind.querySelector('[data-name]:not([hidden])');
      kind.open = wanted ? !kind.hidden : kind.dataset.was === 'true';
      if (!wanted) delete kind.dataset.was;
    }
    // A heading with nothing left under it.
    for (const title of all.querySelectorAll('.sub')) {
      let next = title.nextElementSibling;
      while (next?.matches('[data-name][hidden]')) next = next.nextElementSibling;
      title.hidden = !next?.matches('[data-name]');
    }
    const chosen = all.querySelectorAll('[data-name] input:checked').length, adding = all.closest('form')?.elements.new_food;
    all.querySelector('.sift [role=status]').textContent = !wanted ? '' : [found ? `${found} found` : adding ? 'None called that. Add it below, as something new' : 'None called that', chosen ? `${chosen} chosen` : ''].filter(Boolean).join(', ');
  };
  const ready = () => {
    for (const all of document.querySelectorAll('.fd.finds, .fd .finds')) {
      const field = all.querySelector('.sift');
      if (!field) continue;
      field.hidden = false;
      if (field.querySelector('input').value) find(all);
    }
  };
  document.addEventListener('input', event => { if (event.target.matches?.('.fd .sift input')) find(event.target.closest('.finds')); });
  // Enter here is for finding, not for saving.
  document.addEventListener('keydown', event => { if (event.key === 'Enter' && event.target.matches?.('.fd .sift input')) event.preventDefault(); });
  for (const changed of ['htmx:afterSettle', 'feeding:fresh']) document.addEventListener(changed, ready);
  foyer.onPage(ready);
})();
