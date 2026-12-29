// WalliWidgets — form inputs for widget settings, built from the settings list the server sends
// (docs/protocol.md §5, /api/widgets). It knows the kinds of settings, not the widgets.
(() => {
  'use strict';

  const { el, api, problemText } = WalliApi;
  const SEARCH_DELAY = 300, MIN_QUERY = 2, MAX_QUERY = 100, MAX_LINKS = 10;

  let lastId = 0;                      // a dialog and the board's form can show the same setting
  const newId = () => `setting-${++lastId}`;

  /**
   * One node per setting. A value that is missing in `values` shows as the setting's default.
   * Options: errors ({ name: message }), onChange(name, value) after every change, and emptyPlace:
   * what is used while no place is set. With it, a place also gets a "Use default" button. `parameters`
   * is the server's list of parameters (/api/parameters), to choose from.
   */
  function settingInputs(settings, values, { errors = {}, onChange, emptyPlace, parameters = [] }) {
    const nodes = settings.map((setting) => {
      const value = setting.name in values ? values[setting.name] : setting.default;
      const node = KINDS[setting.kind](setting, value, (next) => onChange(setting.name, next), { emptyPlace, parameters });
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

  /** Puts problems ([{ setting, index, message }]) next to the entries of lists, such as links. */
  function showProblems(nodes, problems) {
    for (const node of nodes) {
      const filled = [...node.querySelectorAll('.link-row')].filter((row) => row.querySelector('input').value.trim());
      for (const slot of node.querySelectorAll('[data-slot=problem]')) slot.textContent = '';
      for (const p of problems)
        if (p.setting === node.dataset.setting && filled[p.index]) filled[p.index].querySelector('[data-slot=problem]').textContent = p.message;
    }
  }

  // ------------------------------------------------------------------ kinds of settings

  const KINDS = { choice: choiceInput, flags: flagsInput, place: placeInput, toggle: toggleInput, links: linksInput, number: numberInput, parameter: parameterInput };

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

  /** Reports every number while it is typed. What isn't one, such as "-", is ignored and replaced on leaving. */
  function numberInput(setting, value, change) {
    const input = el('input', { type: 'number', id: newId(), step: 'any', value });
    let last = value;
    input.addEventListener('input', () => {
      if (input.value === '' || !Number.isFinite(Number(input.value)) || Number(input.value) === last) return;
      last = Number(input.value);
      change(last);
    });
    input.addEventListener('change', () => { input.value = last; });
    return el('div', { className: 'field' }, el('label', { htmlFor: input.id, textContent: setting.label }), input);
  }

  /** A choice of the numeric parameters, with their latest values. One that is gone stays chosen. */
  function parameterInput(setting, value, change, { parameters }) {
    const options = parameters.filter((p) => p.type === 'number').map((p) => ({ value: p.name, label: `${p.name} (${p.value})` }));
    const known = options.find((o) => o.value.toLowerCase() === value.toLowerCase()); // names ignore case
    if (!known) options.push({ value, label: `${value} (unknown)` });
    return choiceInput({ ...setting, options }, known?.value ?? value, change);
  }

  /**
   * One field per link. A link is reported when it is complete: pasted, or typed and left. The server
   * fetches what it gets.
   */
  function linksInput(setting, value, change) {
    const title = el('span', { className: 'group-label', id: newId(), textContent: setting.label });
    const rows = el('div', { className: 'links' });
    const add = el('button', { type: 'button', className: 'btn btn-small', textContent: '+ Add link', onclick: () => addRow('').focus() });
    const inputs = () => [...rows.querySelectorAll('input')];
    const links = () => inputs().map((i) => i.value.trim()).filter(Boolean);
    let reported = JSON.stringify([].concat(value).filter(Boolean)); // a single link can be saved without a list

    const report = () => {
      const now = JSON.stringify(links());
      if (now !== reported) { reported = now; change(links()); }
    };
    const number = () => {
      inputs().forEach((input, i) => input.setAttribute('aria-label', `${setting.label}, ${i + 1}`));
      rows.querySelectorAll('button').forEach((button, i) => button.setAttribute('aria-label', `Remove link ${i + 1}`));
      add.disabled = inputs().length >= MAX_LINKS;
    };

    function addRow(link) {
      const input = el('input', { type: 'text', inputMode: 'url', value: link, placeholder: 'https://…', autocomplete: 'off', spellcheck: false });
      input.addEventListener('change', report);
      input.addEventListener('input', (e) => { if (e.inputType === 'insertFromPaste' || !input.value) report(); });
      input.addEventListener('keydown', (e) => {
        if (e.key !== 'Enter' || e.isComposing) return;
        e.preventDefault();            // it must not submit the form
        report();
      });
      const problem = el('small', { className: 'err' });
      problem.dataset.slot = 'problem';
      problem.setAttribute('role', 'status');
      input.addEventListener('input', () => { problem.textContent = ''; }); // it was about the old link
      const row = el('div', { className: 'link-row' }, input, el('button', { type: 'button', className: 'btn btn-small', textContent: '✕', title: 'Remove', onclick: () => {
        row.remove();
        if (!inputs().length) addRow('');
        number();
        report();
        add.focus();                   // the button that was pressed is gone
      } }), problem);
      rows.append(row);
      number();
      return input;
    }

    for (const link of JSON.parse(reported)) addRow(link);
    if (!inputs().length) addRow('');
    const node = el('div', { className: 'field' }, title, rows, add);
    node.setAttribute('role', 'group');
    node.setAttribute('aria-labelledby', title.id);
    return node;
  }

  function placeInput(setting, value, change, { emptyPlace }) {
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

  window.WalliWidgets = { settingInputs, showErrors, showProblems };
})();
