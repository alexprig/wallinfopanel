// WallInfoPanel board editor (docs/protocol.md §5.2). The server draws the preview, so it always
// matches the panel; this page only lays boxes over it.
(() => {
  'use strict';

  const { $, el, unlock, api, sendJson, errorsFrom, problemText } = WalliApi;
  const B = WalliBoard;
  const HANDLES = ['nw', 'n', 'ne', 'e', 'se', 's', 'sw', 'w'];
  const CENTRE = { x: B.PANEL_W / 2, y: B.PANEL_H / 2 };
  const LEVELS = [['0', 'Black'], ['1', 'Dark grey'], ['2', 'Light grey'], ['3', 'White']];
  const FORMATS = { time: ['HH:mm'], date: ['dd.MM.yyyy', 'd MMMM', 'dddd'] };

  const deviceId = new URLSearchParams(location.search).get('device') ?? '';
  const deviceUrl = `/api/devices/${encodeURIComponent(deviceId)}`;
  const stage = $('#stage'), layersEl = $('#layers'), props = $('#props'), previewImg = $('#preview');

  let components = [];
  let selected = -1;
  let errors = {};                     // component index → { field: message }
  let parameters = [];
  let pictures = {};                   // id → info
  let widgets = {};                    // type → widget, with the values of its shared settings
  const thumbnails = new Map();        // picture id → blob URL
  let savedState = '[]';
  let history = new B.History(savedState);

  const state = () => JSON.stringify(components);
  const isDirty = () => state() !== savedState;

  function setStatus(kind, text) {
    $('#status').hidden = !text;
    $('#status').className = `status status-${kind}`;
    $('#status').textContent = text ?? '';
  }

  /** Runs an action and shows a network failure instead of ignoring it. */
  const guard = (action) => async (...args) => {
    try { await action(...args); } catch (e) { setStatus('error', `That didn't work: ${e.message}`); }
  };

  // ------------------------------------------------------------------ changes

  /** After every change. `done` marks the end of a drag or an input, which is one undo step. */
  function changed({ done = true } = {}) {
    if (done) history.push(state());
    render();
    schedulePreview();
  }

  function select(index, { focus = false } = {}) {
    selected = index;
    render();
    if (focus && index >= 0) items[index].focus();
  }

  function add(component) {
    if (components.length >= B.MAX_COMPONENTS) {
      setStatus('warn', `A board can have at most ${B.MAX_COMPONENTS} components.`);
      return;
    }
    // Several added by click must not hide each other.
    while (components.some((c) => c.x === component.x && c.y === component.y)) {
      const next = B.moveBox(component, 16, 16, true);
      if (next.x === component.x && next.y === component.y) break;
      Object.assign(component, next);
    }
    components.push(component);
    selected = components.length - 1;
    changed();
    items[selected].focus();
  }

  function remove(index) {
    components.splice(index, 1);
    errors = {};
    selected = -1;
    changed();
  }

  function restore(json) {
    if (json === null) return;
    components = JSON.parse(json);
    errors = {};
    if (selected >= components.length) selected = -1;
    render();
    schedulePreview();
  }

  // ------------------------------------------------------------------ preview

  let previewTimer = null, previewBusy = false, previewAgain = false;

  function schedulePreview() {
    clearTimeout(previewTimer);
    previewTimer = setTimeout(guard(loadPreview), 60);
  }

  /** One request at a time; changes made meanwhile are drawn right after it. */
  async function loadPreview() {
    if (previewBusy) { previewAgain = true; return; }
    previewBusy = true;
    previewAgain = false;
    try {
      const res = await sendJson('POST', `${deviceUrl}/board/preview`, { components });
      if (res.ok) {
        const url = URL.createObjectURL(await res.blob());
        const next = new Image();
        next.src = url;
        try { await next.decode(); } catch { /* show it anyway */ }
        const old = previewImg.src;
        previewImg.src = url;
        previewImg.hidden = false;
        if (old.startsWith('blob:')) URL.revokeObjectURL(old);
        showErrors({});
        loadProblems();
      } else {
        showErrors(await errorsFrom(res));
      }
    } finally {
      previewBusy = false;
      if (previewAgain) schedulePreview();
    }
  }

  function showErrors(raw) {
    const { general, byIndex } = B.splitErrors(raw);
    errors = byIndex;
    if (general.length) setStatus('error', general.join(' '));
    else if ($('#status').classList.contains('status-error')) setStatus('info', '');
    render();
  }

  // ------------------------------------------------------------------ boxes on the board

  const items = [];                    // one element per component, same order

  function renderItems() {
    while (items.length > components.length) items.pop().remove();
    while (items.length < components.length) items.push(newItem(items.length));
    components.forEach((c, i) => {
      const item = items[i];
      Object.assign(item.style, {
        left: `${(c.x / B.PANEL_W) * 100}%`, top: `${(c.y / B.PANEL_H) * 100}%`,
        width: `${(c.w / B.PANEL_W) * 100}%`, height: `${(c.h / B.PANEL_H) * 100}%`,
        transform: c.rotation ? `rotate(${c.rotation}deg)` : '',
        zIndex: i === selected ? 1000 : i + 1, // the selected one is always reachable
      });
      item.classList.toggle('selected', i === selected);
      item.classList.toggle('invalid', !!errors[i]);
      item.setAttribute('aria-label', B.describe(c, pictures, widgets));
      const hasHandles = item.childElementCount > 0;
      if (i === selected && !hasHandles) item.append(...HANDLES.map(newHandle));
      else if (i !== selected && hasHandles) item.replaceChildren();
    });
  }

  const newHandle = (dir) => {
    const h = el('span', { className: 'handle' });
    h.dataset.dir = dir;
    return h;
  };

  function newItem(index) {
    const item = el('div', { className: 'item', tabIndex: 0 });
    item.setAttribute('role', 'button');
    item.addEventListener('pointerdown', (e) => startDrag(e, index));
    item.addEventListener('focus', () => { if (selected !== index) select(index); });
    item.addEventListener('keydown', (e) => onItemKey(e, index));
    stage.append(item);
    return item;
  }

  function startDrag(e, index) {
    if (e.button !== 0) return;
    e.preventDefault();
    e.stopPropagation();
    const dir = e.target.dataset.dir;  // set on a handle
    if (selected !== index) select(index);
    const item = items[index];
    item.focus({ preventScroll: true });
    item.setPointerCapture(e.pointerId);
    const component = components[index], start = { ...component };
    const scale = B.PANEL_W / stage.getBoundingClientRect().width;

    let moving = false;
    const move = (ev) => {
      moving ||= Math.hypot(ev.clientX - e.clientX, ev.clientY - e.clientY) > 3; // a click isn't a drag
      if (!moving) return;
      const dx = (ev.clientX - e.clientX) * scale, dy = (ev.clientY - e.clientY) * scale;
      const snap = $('#snap').checked;
      const next = dir
        ? B.resizeBox(start, dir, dx, dy, { snap, ratio: (component.type === 'image') !== ev.shiftKey })
        : B.moveBox(start, dx, dy, snap);
      if (['x', 'y', 'w', 'h'].every((k) => (next[k] ?? component[k]) === component[k])) return;
      Object.assign(component, next);
      changed({ done: false });
    };
    const end = (ev) => {
      item.removeEventListener('pointermove', move);
      item.removeEventListener('pointerup', end);
      item.removeEventListener('pointercancel', end);
      if (ev.type === 'pointercancel') Object.assign(component, start);
      changed();
    };
    item.addEventListener('pointermove', move);
    item.addEventListener('pointerup', end);
    item.addEventListener('pointercancel', end);
  }

  const ARROWS = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] };

  function onItemKey(e, index) {
    if (e.ctrlKey || e.metaKey || e.altKey) return;
    const arrow = ARROWS[e.key];
    if (arrow) {
      const step = e.shiftKey ? B.GRID : 1;
      Object.assign(components[index], B.moveBox(components[index], arrow[0] * step, arrow[1] * step, false));
      changed();
    } else if (e.key === 'Delete' || e.key === 'Backspace') remove(index);
    else if (e.key === 'Escape') { items[index].blur(); select(-1); }
    else return;
    e.preventDefault();
  }

  $('#workspace').addEventListener('pointerdown', () => { if (selected >= 0) select(-1); });

  // ------------------------------------------------------------------ list of components

  function renderLayers() {
    const button = (text, label, disabled, onclick) => {
      const b = el('button', { type: 'button', className: 'btn btn-small btn-ghost', textContent: text, title: label, disabled, onclick });
      b.setAttribute('aria-label', label);
      return b;
    };
    const rows = components.map((c, i) => {
      const name = B.describe(c, pictures, widgets);
      const pick = el('button', { type: 'button', className: `pick${errors[i] ? ' invalid' : ''}`, textContent: name, onclick: () => select(i, { focus: true }) });
      pick.setAttribute('aria-pressed', String(i === selected));
      const shift = (by) => () => {
        components = B.reorder(components, i, by);
        errors = {};
        selected = i + by;
        changed();
        const row = layersEl.children[components.length - 1 - selected]; // the list was rebuilt: keep the focus
        [...row.querySelectorAll('.btn')].find((b) => b.textContent === (by > 0 ? '↑' : '↓') && !b.disabled)?.focus();
      };
      return el('li', {}, pick,
        button('↑', `Bring ${name} forward`, i === components.length - 1, shift(1)),
        button('↓', `Send ${name} back`, i === 0, shift(-1)),
        button('✕', `Delete ${name}`, false, () => remove(i)));
    });
    layersEl.replaceChildren(...rows.reverse());
  }

  // ------------------------------------------------------------------ settings of the selected component

  const charts = WalliCharts.create({ deviceId }); // of the parameters in the selected text; keeps its range
  let selections = 0;                  // a new selection loads the history again

  let propsFor;                        // what the form shows: a component, null for none, undefined = build it

  function renderProps() {
    const c = components[selected] ?? null;
    if (c !== propsFor) {
      propsFor = c;
      props.replaceChildren(...(c ? buildProps(c) : [el('h2', { textContent: 'Nothing selected' }),
        el('p', { className: 'hint', textContent: 'Select something on the board to change it.' })]));
      selections++;
      loadProblems();
    }
    charts.update({ names: c?.type === 'text' ? WalliChartCore.chartsIn(c.text) : [], version: selections });
    if (!c) return;
    for (const input of props.querySelectorAll('[data-field]')) {
      const field = input.dataset.field, value = c[field];
      if (input.type === 'checkbox') input.checked = value;
      else if (input !== document.activeElement) input.value = value ?? '';
      const message = errors[selected]?.[field] ?? '';
      input.toggleAttribute('aria-invalid', false);
      if (message) input.setAttribute('aria-invalid', 'true');
      const slot = props.querySelector(`.err[data-for="${field}"]`);
      if (slot) slot.textContent = message;
    }
    WalliWidgets.showErrors(props.querySelectorAll('[data-setting]'), settingErrors());
  }

  let latestCheck = 0;                 // answers to older checks are ignored

  /** Shows which links of the selected widget can't be loaded, and why. Nothing else waits for it. */
  async function loadProblems() {
    const number = ++latestCheck, c = propsFor;
    if (c?.type !== 'widget' || !widgets[c.widget]?.ownSettings.some((s) => s.kind === 'links')) return;
    try {
      const res = await sendJson('POST', `/api/widgets/${encodeURIComponent(c.widget)}/problems`, c.settings);
      if (res.ok && number === latestCheck) {
        const problems = await res.json();
        if (number === latestCheck) WalliWidgets.showProblems(props.querySelectorAll('[data-setting]'), problems);
      }
    } catch { /* only a hint; the preview reports a lost server */ }
  }

  /** Messages for the selected widget's own settings: { place: '…' }. */
  const settingErrors = () => Object.fromEntries(Object.entries(errors[selected] ?? {})
    .filter(([key]) => key.startsWith('settings.')).map(([key, message]) => [key.slice('settings.'.length), message]));

  /** Wires an input to a component field. `parse` returns undefined for a value to ignore. */
  function bind(input, c, field, parse) {
    input.dataset.field = field;
    input.id = `prop-${field}`;
    const update = (done) => {
      const value = parse(input);
      if (value !== undefined) c[field] = value;
      changed({ done });
      if (done && document.activeElement === input && input.type !== 'checkbox') input.value = c[field] ?? '';
    };
    input.addEventListener('input', () => update(false));
    input.addEventListener('change', () => update(true));
    return input;
  }

  function fieldRow(label, input, hint) {
    const err = el('small', { className: 'err' });
    err.dataset.for = input.dataset.field;
    return el('div', { className: 'field' }, el('label', { htmlFor: input.id, textContent: label }), input,
      hint ? el('small', { className: 'hint', textContent: hint }) : '', err);
  }

  const wholeNumber = (input) => (input.value.trim() === '' || !Number.isInteger(Number(input.value)) ? undefined : Number(input.value));

  const number = (c, label, field, min, max) =>
    fieldRow(label, bind(el('input', { type: 'number', min, max, step: 1 }), c, field, wholeNumber));

  const check = (c, label, field) =>
    el('label', { className: 'check' }, bind(el('input', { type: 'checkbox' }), c, field, (i) => i.checked), label);

  function choice(c, label, field, options, parse = (i) => i.value, hint) {
    const box = el('select', {}, ...options.map(([value, textContent]) => el('option', { value, textContent })));
    return fieldRow(label, bind(box, c, field, parse), hint);
  }

  const background = (c) =>
    choice(c, 'Background', 'background', [['', 'None'], ...LEVELS], (i) => (i.value === '' ? null : Number(i.value)));

  function buildProps(c) {
    const index = selected;
    const place = el('div', { className: 'grid2' },
      number(c, 'X', 'x', -B.MAX_SIDE, B.MAX_SIDE), number(c, 'Y', 'y', -B.MAX_SIDE, B.MAX_SIDE),
      number(c, 'Width', 'w', B.MIN_SIDE, B.MAX_SIDE), number(c, 'Height', 'h', B.MIN_SIDE, B.MAX_SIDE));
    const button = (textContent, onclick, extra = '') => el('button', { type: 'button', className: `btn btn-small ${extra}`, textContent, onclick });
    const actions = el('div', { className: 'actions' },
      button('Duplicate', () => add(B.duplicate(c))),
      button('Delete', () => remove(components.indexOf(c)), 'btn-danger'));
    const own = c.type === 'image' ? pictureProps(c, button) : c.type === 'widget' ? widgetProps(c) : textProps(c);
    return [...own, place, actions, charts.node];
  }

  function textProps(c) {
    const text = bind(el('textarea', { maxLength: 200, spellcheck: false }), c, 'text', (i) => i.value);
    const insert = (placeholder) => () => {
      text.setRangeText(placeholder, text.selectionStart, text.selectionEnd, 'end');
      text.focus();
      text.dispatchEvent(new Event('change'));
    };
    const chips = parameters.flatMap((p) => (FORMATS[p.type] ?? ['']).map((format) => {
      const placeholder = format && format !== p.defaultFormat ? `{${p.name}:${format}}` : `{${p.name}}`;
      return el('button', { type: 'button', className: 'chip', textContent: placeholder, title: `Insert ${placeholder}`, onclick: insert(placeholder) });
    }));
    return [
      el('h2', { textContent: 'Text' }),
      fieldRow('Text', text, 'Leave it empty for a plain box.'),
      el('div', { className: 'chips' }, ...chips),
      el('div', { className: 'grid2' },
        number(c, 'Size', 'size', 8, B.PANEL_H),
        choice(c, 'Align', 'align', [['left', 'Left'], ['center', 'Centre'], ['right', 'Right']]),
        choice(c, 'Colour', 'level', LEVELS, (i) => Number(i.value)),
        background(c)),
      check(c, 'Bold', 'bold'),
      check(c, 'Smooth edges', 'smooth'),
      el('p', { className: 'hint', textContent: 'Smooth edges look better but use grey, so the panel flashes when the text changes. Without them, black and white text on a black or white background changes without flashing.' }),
    ];
  }

  function pictureProps(c, button) {
    const info = pictures[c.pictureId];
    const set = (values) => () => { Object.assign(c, values); changed(); };
    return [
      el('h2', { textContent: 'Picture' }),
      el('p', { className: 'hint', textContent: info ? `${info.name}, ${info.width} × ${info.height} px` : 'This picture no longer exists.' }),
      choice(c, 'Fit', 'fit', [['contain', 'Whole picture'], ['cover', 'Fill the box, crop the rest'], ['stretch', 'Stretch to the box']]),
      number(c, 'Rotation (°)', 'rotation', 0, 359),
      el('div', { className: 'chips' },
        button('Turn 90°', () => { c.rotation = (c.rotation + 90) % 360; changed(); }),
        button('Fill the panel', set({ x: 0, y: 0, w: B.PANEL_W, h: B.PANEL_H, rotation: 0, fit: 'cover' })),
        info ? button('Real size', () => { Object.assign(c, { w: Math.max(B.MIN_SIDE, info.width), h: Math.max(B.MIN_SIDE, info.height) }); changed(); }) : ''),
      check(c, 'Dither (better for photos)', 'dither'),
    ];
  }

  function widgetProps(c) {
    const widget = widgets[c.widget];
    if (!widget) return [el('h2', { textContent: 'Unknown widget' }), el('p', { className: 'hint', textContent: 'The server no longer has this widget. Delete it to save the board.' })];
    const sharedPlace = widget.sharedSettings.find((s) => s.kind === 'place');
    const defaultPlace = sharedPlace && widget.shared[sharedPlace.name];
    return [
      el('h2', { textContent: widget.name }),
      ...WalliWidgets.settingInputs(widget.ownSettings, c.settings, {
        errors: settingErrors(),
        emptyPlace: defaultPlace ? `Default (${defaultPlace.name})` : 'Default (no place chosen)',
        parameters,
        onChange: (name, value) => { c.settings[name] = value; changed(); },
      }),
      background(c),
      check(c, 'Dither instead of grey', 'dither'),
      el('p', { className: 'hint', textContent: 'Black and white dots in place of grey: the widget changes without the panel flashing. Texts get hard edges. Without a background, this needs black and white below the widget too.' }),
    ];
  }

  props.addEventListener('submit', (e) => e.preventDefault());

  // ------------------------------------------------------------------ palette

  const DRAG_TYPE = 'application/x-walli';
  let dragged = null;                  // point → component, while a palette entry is dragged

  /** A palette entry: click adds it in the middle, dragging places it. `make(point)` builds the component. */
  function paletteEntry(make, title, ...content) {
    const chip = el('button', { type: 'button', className: 'chip', draggable: true, title, onclick: () => add(make({ ...CENTRE })) }, ...content);
    chip.addEventListener('dragstart', (e) => { dragged = make; e.dataTransfer.setData(DRAG_TYPE, '1'); e.dataTransfer.effectAllowed = 'copy'; });
    chip.addEventListener('dragend', () => { dragged = null; });
    return chip;
  }

  function renderPalette() {
    $('#basics').replaceChildren(
      paletteEntry((at) => B.newText('Text', at), 'Add a text', 'Text'),
      paletteEntry((at) => B.newBox(at), 'Add a filled box', 'Box'));
    $('#parameters').replaceChildren(...parameters.map((p) =>
      paletteEntry((at) => B.newParameter(p, at), `Add {${p.name}}`, p.name, el('small', { textContent: p.value }))));
    $('#widgets').replaceChildren(...Object.values(widgets).map((w) => {
      const settings = el('button', { type: 'button', className: 'btn btn-small', textContent: '⚙\uFE0E', title: `Settings of all ${w.name} widgets`, onclick: () => openWidgetDialog(w) });
      settings.setAttribute('aria-label', settings.title);
      settings.hidden = !w.sharedSettings.length;
      return el('div', { className: 'widget-item' }, paletteEntry((at) => B.newWidget(w, at), `Add ${w.name}`, w.name), settings);
    }));
    $('#pictures').replaceChildren(...Object.values(pictures).map((p) => {
      const remove = el('button', { type: 'button', className: 'remove', textContent: '✕', title: `Delete ${p.name} from the library`, onclick: guard(() => deletePicture(p)) });
      remove.setAttribute('aria-label', remove.title);
      return el('div', { className: 'picture-item' },
        paletteEntry((at) => B.newPicture(p, at), `Add ${p.name}`,
          el('img', { src: thumbnails.get(p.id) ?? '', alt: '', draggable: false }), el('span', { className: 'name', textContent: p.name })),
        remove);
    }));
  }

  async function loadPictures() {
    const res = await api('/api/pictures');
    if (!res.ok) throw new Error(await problemText(res));
    pictures = Object.fromEntries((await res.json()).map((p) => [p.id, p]));
    await Promise.all(Object.keys(pictures).filter((id) => !thumbnails.has(id)).map(async (id) => {
      const image = await api(`/api/pictures/${id}`);
      if (image.ok) thumbnails.set(id, URL.createObjectURL(await image.blob()));
    }));
    renderPalette();
    propsFor = undefined;              // the picture's name may be known now
    render();
  }

  async function upload(file, at) {
    if (!file) return;
    setStatus('busy', `Uploading ${file.name}…`);
    const body = new FormData();
    body.append('file', file, file.name || 'picture');
    const res = await api('/api/pictures', { method: 'POST', body });
    if (!res.ok) { setStatus('error', `Upload failed: ${await problemText(res)}`); return; }
    const picture = await res.json();
    await loadPictures();
    setStatus('info', '');
    add(B.newPicture(picture, at));
  }

  async function deletePicture(picture) {
    if (components.some((c) => c.pictureId === picture.id)) {
      setStatus('warn', `${picture.name} is on this board. Delete it from the board first.`);
      return;
    }
    if (!confirm(`Delete ${picture.name} from the library? This can't be undone.`)) return;
    const res = await api(`/api/pictures/${picture.id}`, { method: 'DELETE' });
    if (!res.ok && res.status !== 404) { setStatus('error', await problemText(res)); return; }
    await loadPictures();
  }

  $('#btn-upload').addEventListener('click', () => $('#file').click());
  $('#file').addEventListener('change', guard(async () => {
    const file = $('#file').files[0];
    $('#file').value = '';
    await upload(file, { ...CENTRE });
  }));

  const accepts = (e) => dragged || e.dataTransfer?.types?.includes('Files');
  stage.addEventListener('dragover', (e) => {
    if (!accepts(e)) return;
    e.preventDefault();
    e.dataTransfer.dropEffect = 'copy';
    stage.classList.add('drop');
  });
  stage.addEventListener('dragleave', (e) => { if (!stage.contains(e.relatedTarget)) stage.classList.remove('drop'); });
  stage.addEventListener('drop', guard(async (e) => {
    stage.classList.remove('drop');
    if (!accepts(e)) return;
    e.preventDefault();
    const rect = stage.getBoundingClientRect(), scale = B.PANEL_W / rect.width;
    const at = { x: (e.clientX - rect.left) * scale, y: (e.clientY - rect.top) * scale };
    if (dragged) add(dragged(at));
    else await upload(e.dataTransfer.files[0], at);
  }));

  // ------------------------------------------------------------------ shared settings of a widget

  const widgetDialog = $('#widget-dialog');
  let edited = null;                   // { widget, values } while the dialog is open

  function openWidgetDialog(widget) {
    edited = { widget, values: { ...widget.shared } };
    $('#widget-title').textContent = `${widget.name} settings`;
    $('#widget-note').textContent = `Used by every ${widget.name} widget on all panels.`;
    $('#widget-credit').hidden = !widget.credit;
    Object.assign($('#widget-credit a'), { textContent: widget.credit ?? '', href: widget.creditUrl ?? '' });
    $('#widget-error').textContent = '';
    $('#widget-settings').replaceChildren(...WalliWidgets.settingInputs(widget.sharedSettings, edited.values, {
      onChange: (name, value) => { edited.values[name] = value; },
    }));
    widgetDialog.showModal();
  }

  async function saveWidgetSettings() {
    const { widget, values } = edited;
    const fields = [...$('#widget-settings').children];
    $('#widget-save').disabled = true;
    try {
      const res = await sendJson('PUT', `/api/widgets/${encodeURIComponent(widget.type)}/settings`, values);
      const problems = res.ok ? {} : await errorsFrom(res);
      WalliWidgets.showErrors(fields, problems);
      $('#widget-error').textContent = Object.entries(problems)
        .filter(([key]) => !widget.sharedSettings.some((s) => s.name === key)).flatMap(([, messages]) => messages).join(' ');
      if (!res.ok) return;
      widget.shared = await res.json();
      widgetDialog.close();
      propsFor = undefined;            // the form names the default place
      render();
      schedulePreview();
    } catch (e) {                      // the page's status line is behind the dialog
      $('#widget-error').textContent = `That didn't work: ${e.message}`;
    } finally {
      $('#widget-save').disabled = false;
    }
  }

  $('#widget-cancel').addEventListener('click', () => widgetDialog.close());
  $('#widget-form').addEventListener('submit', (e) => { e.preventDefault(); saveWidgetSettings(); }); // stay open until the server accepted it

  // ------------------------------------------------------------------ save, undo, leave

  let saving = false;

  const save = guard(async () => {
    if (saving || !isDirty()) return;
    saving = true;
    render();
    const sent = state();
    try {
      const res = await sendJson('PUT', `${deviceUrl}/board`, { components });
      if (!res.ok) {
        showErrors(await errorsFrom(res));
        if (Object.keys(errors).length) setStatus('error', 'Not saved. Correct the values marked in red.');
        return;
      }
      savedState = sent;
      setStatus('ok', 'Saved. The panel shows it after its next update.');
    } finally {
      saving = false;
      render();
    }
  });

  $('#btn-save').addEventListener('click', save);
  $('#btn-undo').addEventListener('click', () => restore(history.undo()));
  $('#btn-redo').addEventListener('click', () => restore(history.redo()));
  document.addEventListener('keydown', (e) => {
    if (!(e.ctrlKey || e.metaKey) || $('#editor').hidden) return;
    const key = e.key.toLowerCase();
    if (widgetDialog.open) { if (key === 's') e.preventDefault(); return; } // no "Save page" of the browser
    if (key === 's') { e.preventDefault(); document.activeElement?.blur?.(); save(); return; }
    if (e.target.matches('textarea, input:not([type=checkbox])')) return; // the field's own undo
    if (key === 'z') { e.preventDefault(); restore(e.shiftKey ? history.redo() : history.undo()); }
    else if (key === 'y') { e.preventDefault(); restore(history.redo()); }
  });
  addEventListener('beforeunload', (e) => { if (isDirty()) e.preventDefault(); });

  function render() {
    renderItems();
    renderLayers();
    renderProps();
    $('#btn-undo').disabled = !history.canUndo;
    $('#btn-redo').disabled = !history.canRedo;
    $('#btn-save').disabled = saving || !isDirty();
    $('#save-state').textContent = saving ? 'saving…' : isDirty() ? 'unsaved changes' : 'saved';
    if (isDirty() && $('#status').classList.contains('status-ok')) setStatus('info', '');
  }

  /** The editor stays hidden until the board is loaded, so an empty one can't be saved over it. */
  let loaded = false, locked = true;
  function showEditor() {
    $('#editor').hidden = $('#commands').hidden = locked || !loaded;
  }

  async function start() {
    await unlock((isLocked) => {
      locked = isLocked;
      if (isLocked) widgetDialog.close(); // it would cover the key form
      showEditor();
    });
    const [device, board, values, widgetList] = await Promise.all([api(deviceUrl), api(`${deviceUrl}/board`), api(`/api/parameters?device=${encodeURIComponent(deviceId)}`), api('/api/widgets')]);
    for (const res of [device, board, values, widgetList]) {
      if (res.ok) continue;
      setStatus('error', `The board can't be opened: ${await problemText(res)}`);
      return;
    }
    const { name, intervalSeconds, lowBattMv } = await device.json();
    charts.update({ intervalSeconds, lowBattMv });
    $('#title').textContent = `Board of ${name}`;
    document.title = `${name} · Board · WallInfoPanel Admin`;
    components = (await board.json()).components;
    parameters = await values.json();
    widgets = Object.fromEntries((await widgetList.json()).map((w) => [w.type, w]));
    savedState = state();
    history = new B.History(savedState);
    loaded = true;
    showEditor();
    renderPalette();
    render();
    schedulePreview();
    await loadPictures();
  }

  guard(start)();
})();
