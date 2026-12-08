// The sample player: plays a recording saved by Rail Narrator and draws its highlight on the page
// from the timings saved with it, by the app's own rules (CueScheduler.Resolve): before a
// passage's first word nothing is lit; inside a word, that word; in a gap between words, the word
// before; a passage with no word timing is lit whole. A passage spoken in other words than the
// page's (maths interpreted by a model, or read by rule) is violet, as in the app; where such a
// passage keeps words of the page, each kept word is lit as read, and what it says between them
// (a phrase cue, "g": "p") lights the part of the page it explains, in violet.
(function () {
  'use strict';

  var RECORDINGS = {
    'maeve/claude':  { file: 'maeve-claude',       label: 'Maeve · maths by Claude' },
    'maeve/formula': { file: 'maeve-formula',      label: 'Maeve · maths by the formula model' },
    'maeve/nothing': { file: 'maeve-nothing',      label: 'Maeve · nothing set up for maths' },
    'hugh/claude':   { file: 'phonon-hugh-claude', label: 'Hugh · maths by Claude' },
    'hugh/formula':  { file: 'phonon-hugh',        label: 'Hugh · maths by the formula model' },
    'harper/claude': { file: 'phonon-harper-claude', label: 'Harper · maths by Claude' },
    'harper/formula':{ file: 'phonon-harper',      label: 'Harper · maths by the formula model' },
    'easton/claude': { file: 'phonon-easton-claude', label: 'Easton · maths by Claude' },
    'easton/formula':{ file: 'phonon-easton',      label: 'Easton · maths by the formula model' }
  };
  var PAGE_W = 595.28;
  var CONTENT_LEFT = 60, CONTENT_RIGHT = 536;   // points: the text block with a little margin
  var PAD = 1, RADIUS = 1.5;                     // NarrationHighlightStyle's padding and corners

  var $ = function (id) { return document.getElementById(id); };
  var viewport = $('viewport'), sheet = $('sheet'), overlay = $('overlay');
  if (!viewport || !overlay) return;
  var playBtn = $('play'), seek = $('seek'), tNow = $('t-now'), tTotal = $('t-total');
  var nowBox = $('now'), nowTags = $('now-tags'), nowText = $('now-text'), nowWhy = $('now-why');
  var mathsHint = $('maths-hint'), scriptList = $('script-list');
  var reduceMotion = window.matchMedia('(prefers-reduced-motion: reduce)').matches;

  var audio = new Audio();
  audio.preload = 'metadata';
  var state = { voice: 'maeve', maths: 'claude', data: null, key: null, passage: -1, word: -2, raf: 0, scale: 1 };
  var cache = {};

  function fmt(s) {
    if (!isFinite(s) || s < 0) s = 0;
    var m = Math.floor(s / 60), r = Math.floor(s % 60);
    return m + ':' + (r < 10 ? '0' : '') + r;
  }

  function load(key) {
    if (cache[key]) return Promise.resolve(cache[key]);
    return fetch('samples/' + RECORDINGS[key].file + '.json')
      .then(function (r) { if (!r.ok) throw new Error(r.status); return r.json(); })
      .then(function (d) { cache[key] = d; return d; });
  }

  function isPara(p) { return p.provenance === 'ModelGenerated' || p.provenance === 'LocalRule'; }

  // Rectangles are [page, left, top, width, height] in PDF points. Word rectangles of a passage lit
  // whole are joined along each line, as the app draws a sentence.
  function joinLines(rects) {
    // Group into lines by vertical overlap (a subscript or a tall glyph moves a word's top), then
    // join neighbours along each line.
    var lines = [];
    rects.slice().sort(function (a, b) { return (a[2] + a[4] / 2) - (b[2] + b[4] / 2); }).forEach(function (r) {
      var mid = r[2] + r[4] / 2;
      var line = lines.find(function (l) { return l.page === r[0] && mid >= l.top && mid <= l.bottom; });
      if (line) { line.items.push(r); line.top = Math.min(line.top, r[2]); line.bottom = Math.max(line.bottom, r[2] + r[4]); }
      else lines.push({ page: r[0], top: r[2], bottom: r[2] + r[4], items: [r] });
    });
    var out = [];
    lines.forEach(function (line) {
      var run = null;
      line.items.sort(function (a, b) { return a[1] - b[1]; }).forEach(function (r) {
        if (run && r[1] - (run[1] + run[3]) < 8) {
          var right = Math.max(run[1] + run[3], r[1] + r[3]), top = Math.min(run[2], r[2]);
          var bottom = Math.max(run[2] + run[4], r[2] + r[4]);
          run = [run[0], run[1], top, right - run[1], bottom - top];
          out[out.length - 1] = run;
        } else {
          run = r.slice();
          out.push(run);
        }
      });
    });
    return out;
  }

  // The passage under the pointer is outlined faintly beneath the highlight: clicking reads from it.
  var drawn = { rects: [], para: false }, hover = -1;
  function rectSvg(cls, r) {
    return '<rect class="' + cls + '" x="' + (r[1] - PAD) + '" y="' + (r[2] - PAD) +
      '" width="' + (r[3] + 2 * PAD) + '" height="' + (r[4] + 2 * PAD) + '" rx="' + RADIUS + '"/>';
  }
  function draw(rects, para) {
    drawn = { rects: rects, para: para };
    var svg = '';
    if (hover >= 0 && state.data && hover !== state.passage)
      joinLines(state.data.passages[hover].rects).forEach(function (r) { svg += rectSvg('hover', r); });
    rects.forEach(function (r) { svg += rectSvg('hl' + (para ? ' hl--para' : ''), r); });
    overlay.innerHTML = svg;
  }

  function passageAt(t) {
    var ps = state.data.passages;
    for (var i = ps.length - 1; i >= 0; i--) if (t >= ps[i].start) return i;
    return 0;
  }

  // -1: before the first word; n: the word holding t, or the last one that ended before it.
  function wordAt(p, local) {
    var ws = p.words, held = -1;
    for (var i = 0; i < ws.length; i++) {
      if (local >= ws[i].s && local < ws[i].e) return i;
      if (ws[i].e <= local) held = i;
    }
    return held;
  }

  function follow(rects) {
    if (!rects.length) return;
    var top = Infinity, bottom = -Infinity;
    rects.forEach(function (r) { top = Math.min(top, r[2]); bottom = Math.max(bottom, r[2] + r[4]); });
    var s = state.scale, y0 = top * s + 18, y1 = bottom * s + 18;
    var view = viewport.clientHeight, at = viewport.scrollTop;
    if (y0 < at + view * 0.15 || y1 > at + view * 0.8) {
      var target = Math.max(0, y0 - view * 0.35);
      viewport.scrollTo({ top: target, behavior: reduceMotion ? 'auto' : 'smooth' });
    }
  }

  function tag(label) { return '<span class="tag-sm' + (label.para ? ' tag-sm--para' : '') + '">' + label.text + '</span>'; }
  function L(text, para) { return { text: text, para: !!para }; }

  function escapeHtml(s) { return s.replace(/[&<>"]/g, function (c) { return { '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;' }[c]; }); }

  function describe(p) {
    var tags = [], why = '';
    var kind = { Heading: 'Heading', Prose: 'Text', DisplayMath: 'Equation' }[p.kind] || p.kind;
    tags.push(L(kind));
    switch (p.provenance) {
      case 'ModelGenerated':
        tags.push(L('Maths interpreted by Claude', true));
        why = p.words.length
          ? 'Spoken in other words than the page’s. The words it keeps from the page are lit as they are said; while it explains, the part of the page it explains is lit in violet.'
          : 'Spoken in other words than the page’s, so the highlight is violet.';
        break;
      case 'LocalRule':
        tags.push(L('Equation read by rule', true));
        why = 'The formula model transcribed the equation and the narrator read the notation aloud.';
        break;
      case 'FailureAnnouncement':
        tags.push(L('Announced, not read'));
        why = 'With no formula model and no language model, an equation on a line of its own is announced.';
        break;
      default:
        tags.push(L('As printed'));
    }
    if (p.words.length) tags.push(L({ ForcedAlignment: 'Word timing: word aligner', ModelAttention: 'Word timing: Phonon', NativeDuration: 'Word timing: Kokoro' }[p.timing] || 'Word timing'));
    else if (p.provenance === 'SourceVerbatim') why = why || 'The voice could not time this passage word for word (it holds maths read as printed), so it is lit whole.';
    return { tags: tags, why: why };
  }

  function showPassage(i) {
    var p = state.data.passages[i];
    var d = describe(p);
    nowTags.innerHTML = d.tags.map(tag).join('');
    nowWhy.textContent = d.why;
    nowBox.classList.toggle('now--para', isPara(p));
    Array.prototype.forEach.call(scriptList.children, function (li, k) {
      li.classList.toggle('is-current', k === i);
    });
  }

  function showWord(p, w) {
    if (w < 0 || !p.words.length) { nowText.textContent = p.text; return; }
    var word = p.words[w];
    var a = word.at, b = word.at + word.n;
    nowText.innerHTML = escapeHtml(p.text.slice(0, a)) + '<mark>' + escapeHtml(p.text.slice(a, b)) + '</mark>' + escapeHtml(p.text.slice(b));
  }

  function render(force) {
    if (!state.data) return;
    var t = audio.currentTime;
    var i = passageAt(t), p = state.data.passages[i];
    var local = t - p.start;
    var w = p.words.length ? wordAt(p, local) : -2;
    if (!force && i === state.passage && w === state.word) return;
    var passageChanged = i !== state.passage;
    state.passage = i; state.word = w;
    if (passageChanged || force) showPassage(i);
    var rects;
    if (w === -2) rects = joinLines(p.rects);         // no word timing: the whole passage
    else if (w === -1) rects = [];                    // before the first word
    else rects = p.words[w].g === 'p' ? joinLines(p.words[w].rects) : p.words[w].rects;
    // A word a paraphrase keeps is lit as read; the rest of an interpreted passage in violet.
    draw(rects, isPara(p) && (w < 0 || p.words[w].g === 'p'));
    showWord(p, w);
    follow(rects.length ? rects : p.rects);
  }

  function tick() {
    render(false);
    if (!seek.matches(':active')) seek.value = audio.currentTime;
    tNow.textContent = fmt(audio.currentTime);
    if (!audio.paused) state.raf = requestAnimationFrame(tick);
  }

  function setPlaying(on) {
    playBtn.setAttribute('aria-label', on ? 'Pause' : 'Play');
    $('play-icon').innerHTML = on
      ? '<path d="M7 5h3.5v14H7zM13.5 5H17v14h-3.5z"/>'
      : '<path d="M8 5.5v13l10.5-6.5z"/>';
  }

  function stopMini() { document.querySelectorAll('.mini-play').forEach(function (b) { if (b._audio) { b._audio.pause(); } }); }

  // Said in the player rather than failing silently: a play that is refused for any reason but the
  // browser's own autoplay rule, or a recording that cannot be fetched or decoded.
  function failed(what) {
    setPlaying(false);
    nowTags.innerHTML = '';
    nowWhy.textContent = '';
    nowText.textContent = what;
  }
  function play() {
    stopMini();
    audio.play().catch(function (e) {
      if (e && e.name !== 'NotAllowedError' && e.name !== 'AbortError') failed('The recording could not be played here (' + e.name + ').');
    });
  }
  audio.addEventListener('error', function () {
    failed('The recording could not be loaded. Check the connection and reload the page.');
  });

  audio.addEventListener('play', function () { setPlaying(true); cancelAnimationFrame(state.raf); state.raf = requestAnimationFrame(tick); });
  audio.addEventListener('pause', function () { setPlaying(false); tick(); });
  audio.addEventListener('ended', function () { setPlaying(false); });
  audio.addEventListener('seeked', function () { render(true); tick(); });
  audio.addEventListener('loadedmetadata', function () {
    seek.max = audio.duration; tTotal.textContent = fmt(audio.duration);
  });

  playBtn.addEventListener('click', function () { if (audio.paused) play(); else audio.pause(); });
  seek.addEventListener('input', function () { audio.currentTime = parseFloat(seek.value); });

  function passageUnder(e) {
    if (!state.data) return -1;
    var box = overlay.getBoundingClientRect();
    var x = (e.clientX - box.left) / box.width * PAGE_W;
    var y = (e.clientY - box.top) / box.height * 841.89;
    var ps = state.data.passages;
    for (var i = 0; i < ps.length; i++) {
      if (ps[i].rects.some(function (r) { return x >= r[1] - 3 && x <= r[1] + r[3] + 3 && y >= r[2] - 3 && y <= r[2] + r[4] + 3; })) return i;
    }
    return -1;
  }

  // Clicking a sentence on the page reads from there, as in the app.
  overlay.addEventListener('click', function (e) {
    var i = passageUnder(e);
    if (i >= 0) { audio.currentTime = state.data.passages[i].start + 0.001; play(); }
  });
  overlay.addEventListener('mousemove', function (e) {
    var i = passageUnder(e);
    if (i !== hover) { hover = i; overlay.style.cursor = i >= 0 ? 'pointer' : 'default'; draw(drawn.rects, drawn.para); }
  });
  overlay.addEventListener('mouseleave', function () {
    if (hover !== -1) { hover = -1; draw(drawn.rects, drawn.para); }
  });

  function buildScript() {
    scriptList.innerHTML = '';
    state.data.passages.forEach(function (p, i) {
      var li = document.createElement('li');
      var b = document.createElement('button');
      b.type = 'button';
      var d = describe(p);
      b.innerHTML = '<span class="script__kind">' + [fmt(p.start)].concat(d.tags.map(function (t) { return t.text; })).join(' · ') + '</span>' + escapeHtml(p.text);
      b.addEventListener('click', function () { audio.currentTime = p.start + 0.001; play(); });
      li.appendChild(b);
      scriptList.appendChild(li);
    });
  }

  // When the recording changes, carry on at the same place on the page: the passage whose first
  // rectangle is nearest the one being read, from its start.
  function carryOver(oldData, oldTime, newData) {
    if (!oldData) return 0;
    var from = oldData.passages[passageAtIn(oldData, oldTime)];
    if (!from.rects.length) return 0;
    var a = from.rects[0], best = 0, dist = Infinity;
    newData.passages.forEach(function (p) {
      if (!p.rects.length) return;
      var b = p.rects[0];
      var dd = Math.abs(a[2] - b[2]) * 4 + Math.abs(a[1] - b[1]);
      if (dd < dist) { dist = dd; best = p.start; }
    });
    return best;
  }
  function passageAtIn(d, t) { for (var i = d.passages.length - 1; i >= 0; i--) if (t >= d.passages[i].start) return i; return 0; }

  function select(voice, maths) {
    // Every voice was recorded with Claude and with the formula model; "nothing set up" with Maeve only.
    if (!RECORDINGS[voice + '/' + maths]) maths = 'formula';
    var key = voice + '/' + maths;
    if (key === state.key) return;
    var wasPlaying = !audio.paused, oldData = state.data, oldTime = audio.currentTime;
    state.voice = voice; state.maths = maths; state.key = key;
    document.querySelectorAll('#voices .chip').forEach(function (c) { c.setAttribute('aria-pressed', String(c.dataset.voice === voice)); });
    document.querySelectorAll('#maths-modes .chip').forEach(function (c) {
      c.setAttribute('aria-pressed', String(c.dataset.maths === maths));
      c.disabled = !RECORDINGS[voice + '/' + c.dataset.maths];
      c.title = c.disabled ? 'Recorded with Maeve only' : '';
    });
    mathsHint.textContent = RECORDINGS[voice + '/nothing'] ? '' : '\u201cNothing set up\u201d was recorded with Maeve only.';
    load(key).then(function (data) {
      if (state.key !== key) return;
      var start = carryOver(oldData, oldTime, data);
      audio.pause();
      state.data = data; state.passage = -1; state.word = -2;
      audio.src = 'samples/' + RECORDINGS[key].file + '.mp3';
      tTotal.textContent = fmt(data.seconds); seek.max = data.seconds;
      buildScript();
      var go = function () {
        audio.removeEventListener('loadedmetadata', go);
        // The first recording keeps the invitation until it is played; a change of recording shows
        // where the reading carries on.
        if (!oldData) return;
        audio.currentTime = start;
        render(true); tick();
        if (wasPlaying) play();
      };
      audio.addEventListener('loadedmetadata', go);
      audio.load();
      if (!oldData) { nowTags.innerHTML = ''; nowWhy.textContent = ''; nowText.textContent = 'Press play, or click a sentence on the page.'; }
    }).catch(function () {
      nowText.textContent = 'The recording could not be loaded.';
    });
  }

  document.querySelectorAll('#voices .chip').forEach(function (c) {
    c.addEventListener('click', function () { select(c.dataset.voice, state.maths); });
  });
  document.querySelectorAll('#maths-modes .chip').forEach(function (c) {
    c.addEventListener('click', function () { select(state.voice, c.dataset.maths); });
  });

  // Size the page so its text block fills the viewport's width.
  function layout() {
    var width = viewport.clientWidth - 2;
    var s = width / (CONTENT_RIGHT - CONTENT_LEFT);
    state.scale = s;
    sheet.style.width = (PAGE_W * s) + 'px';
    sheet.style.height = (841.89 * s) + 'px';
    sheet.style.marginLeft = (-CONTENT_LEFT * s) + 'px';
  }
  window.addEventListener('resize', layout);
  layout();

  // Space plays and pauses while the player has focus (not when a button already handles it).
  $('player').addEventListener('keydown', function (e) {
    if (e.key === ' ' && e.target === viewport) { e.preventDefault(); if (audio.paused) play(); else audio.pause(); }
  });
  viewport.tabIndex = 0;

  select('maeve', 'claude');

  // The three short clips of equation (1).
  document.querySelectorAll('.mini-play').forEach(function (b) {
    var label = b.innerHTML;
    b.addEventListener('click', function () {
      if (!b._audio) {
        b._audio = new Audio(b.dataset.src);
        b._audio.addEventListener('play', function () { b.innerHTML = label.replace('M8 5.5v13l10.5-6.5z', 'M7 5h3.5v14H7zM13.5 5H17v14h-3.5z').replace('>Play <', '>Pause <'); });
        var reset = function () { b.innerHTML = label; };
        b._audio.addEventListener('pause', reset);
        b._audio.addEventListener('ended', reset);
        b._audio.addEventListener('error', function () { b.innerHTML = label.replace('>Play <', '>Could not load <'); b.disabled = true; });
      }
      if (b._audio.paused) {
        audio.pause();
        stopMini();
        b._audio.currentTime = b._audio.ended ? 0 : b._audio.currentTime;
        b._audio.play().catch(function () {});
      } else {
        b._audio.pause();
      }
    });
  });
})();
