// WalliWidgets — form inputs for widget settings, built from the settings list the server sends
// (docs/protocol.md §5, /api/widgets). It knows the kinds of settings, not the widgets.
(() => {
  'use strict';

  const { el, api, problemText } = WalliApi;
  const SEARCH_DELAY = 300, MIN_QUERY = 2, MAX_QUERY = 100;

  let lastId = 0;                      // a dialog and the board's form can show the same setting
  const newId = () => `setting-${++lastId}`;

  /**
   * One node per setting. A value that is missing in `values` shows as the setting's default.
   * Options: errors ({ name: message }), onChange(name, value) after every change, and emptyPlace:
   * what is used while no place is set. With it, a place also gets a "Use default" button.
   */
  function settingInputs(settings, values, { errors = {}, onChange, emptyPlace }) {
    const nodes = settings.map((setting) => {
      const value = setting.name in values ? values[setting.name] : setting.default;
      const node = KINDS[setting.kind](setting, value, (next) => onChange(setting.name, next), emptyPlace);
      node.dataset.setting = setting.name;
      const error = el('small', { className: 'err' });
      error.dataset.slot = 'error';    // a failed search has the class err too
      node.append(setting.hint ? el('small', { className: 'hint', textContent: setting.hint }) : '', error);
      return node;
    });
    showErrors(nodes, errors);
    return nodes;
  }

  /** Puts the messages next to their settings without rebuilding anything, so the focus stays. */
  function showErrors(nodes, errors) {
    for (const node of nodes) {
      const message = [].concat(errors[node.dataset.setting] ?? []).join(' ');
      node.querySelector('[data-slot=error]').textContent = message;
      for (const input of node.querySelectorAll('input, select')) {
        if (message) input.setAttribute('aria-invalid', 'true');
        else input.removeAttribute('aria-invalid');
      }
    }
  }

  // ------------------------------------------------------------------ kinds of settings

  const KINDS = { choice: choiceInput, flags: flagsInput, place: placeInput, toggle: toggleInput, link: linkInput };

  function choiceInput(setting, value, change) {
    const select = el('select', { id: newId() },
      ...setting.options.map((o) => el('option', { value: o.value, textContent: o.label })));
    select.value = value;
    select.addEventListener('change', () => change(select.value));
    return el('div', { className: 'field' }, el('label', { htmlFor: select.id, textContent: setting.label }), select);
  }

  function flagsInput(setting, value, change) {
    const boxes = setting.options.map((o) => el('input', { type: 'checkbox', value: o.value, checked: value.includes(o.value) }));
    const ticked = () => boxes.filter((b) => b.checked);
    const keepOne = () => { for (const b of boxes) b.disabled = b.checked && ticked().length === 1; };
    for (const b of boxes) b.addEventListener('change', () => { keepOne(); change(ticked().map((t) => t.value)); });
    keepOne();

    const title = el('span', { className: 'group-label', id: newId(), textContent: setting.label });
    const node = el('div', { className: 'field' }, title,
      ...boxes.map((b, i) => el('label', { className: 'check' }, b, setting.options[i].label)));
    node.setAttribute('role', 'group');
    node.setAttribute('aria-labelledby', title.id);
    return node;
  }

  function toggleInput(setting, value, change) {
    const box = el('input', { type: 'checkbox', checked: value });
    box.addEventListener('change', () => change(box.checked));
    return el('div', { className: 'field' }, el('label', { className: 'check' }, box, setting.label));
  }

  /** Reports a link when it is complete: pasted, or typed and left. The server fetches what it gets. */
  function linkInput(setting, value, change) {
    const input = el('input', { type: 'text', inputMode: 'url', id: newId(), value, placeholder: 'https://…', autocomplete: 'off', spellcheck: false });
    let reported = value;
    const report = () => {
      const link = input.value.trim();
      if (link !== reported) change(reported = link);
    };
    input.addEventListener('change', report);
    input.addEventListener('input', (e) => { if (e.inputType === 'insertFromPaste' || !input.value) report(); });
    input.addEventListener('keydown', (e) => {
      if (e.key !== 'Enter' || e.isComposing) return;
      e.preventDefault();              // it must not submit the form
      report();
    });
    return el('div', { className: 'field' }, el('label', { htmlFor: input.id, textContent: setting.label }), input);
  }

  function placeInput(setting, value, change, emptyPlace) {
    const current = el('span', { className: 'place-name', id: newId() });
    const useDefault = el('button', { type: 'button', className: 'btn btn-small', textContent: 'Use default' });
    const search = el('input', { type: 'text', id: newId(), maxLength: MAX_QUERY, placeholder: 'Search for a city', autocomplete: 'off', spellcheck: false });
    search.setAttribute('aria-describedby', current.id);
    const message = el('small', { className: 'hint' });
    message.setAttribute('role', 'status');
    const results = el('ul', { className: 'places' });
    results.setAttribute('aria-label', 'Places found');

    let timer = null, latest = 0;      // number of the latest query; answers to older ones are ignored

    const showCurrent = (place) => {
      current.textContent = place?.name ?? emptyPlace ?? 'No place chosen';
      useDefault.hidden = emptyPlace === undefined || !place;
    };
    const show = (text, places = [], failed = false) => {
      message.textContent = text;
      message.className = failed ? 'err' : 'hint';
      results.replaceChildren(...places.map((p) => el('li', {}, el('button', { type: 'button', onclick: () => choose(p) },
        el('span', { textContent: p.name }), ' ', el('small', { textContent: p.region })))));
    };
    const cancel = () => { clearTimeout(timer); return ++latest; };

    function choose(found) {
      cancel();
      const place = found && { name: found.name, latitude: found.latitude, longitude: found.longitude };
      search.value = '';
      show('');
      showCurrent(place);
      search.focus();                  // the button that was pressed is gone
      change(place);
    }

    async function find(query, number) {
      let places = [], error = '';
      try {
        const res = await api(`/api/places?query=${encodeURIComponent(query)}`);
        if (res.ok) places = await res.json();
        else error = await problemText(res);
      } catch (e) { error = `The search didn't work: ${e.message}`; }
      if (number !== latest) return;
      show(error || (places.length ? '' : 'No places found'), places, !!error);
    }

    function searchAfter(delay) {
      const number = cancel(), query = search.value.trim();
      if (query.length < MIN_QUERY) show('');
      else timer = setTimeout(find, delay, query, number);
    }
    search.addEventListener('input', () => searchAfter(SEARCH_DELAY));
    search.addEventListener('keydown', (e) => {
      if (e.key !== 'Enter' || e.isComposing) return;
      e.preventDefault();              // Enter searches; it must not submit the form
      searchAfter(0);
    });
    useDefault.addEventListener('click', () => choose(null));

    showCurrent(value);
    return el('div', { className: 'field' }, el('label', { htmlFor: search.id, textContent: setting.label }),
      el('div', { className: 'place-now' }, current, useDefault), search, message, results);
  }

  window.WalliWidgets = { settingInputs, showErrors };
})();
