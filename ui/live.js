export function el(tag, props = {}, ...children) {
  const node = Object.assign(document.createElement(tag), props);
  node.append(...children.filter(Boolean));
  return node;
}

export function showError(message) {
  const $ = id=>document.getElementById(id);
  $('error').textContent = message ?? '';
  $('error').hidden = !message;
}

export function button(label, className, onclick, id) {
  const node = el('button', { textContent: label, className, onclick });
  node.dataset.focus = id;
  return node;
}

export function when(time) {
  const date = new Date(time);
  const clock = date.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
  if (date.toDateString() === new Date().toDateString()) return clock;
  return `${date.toLocaleDateString([], { weekday: 'short', day: 'numeric', month: 'short' })}, ${clock}`;
}

export function windowName(minutes) {
  if (minutes === 10080) return 'Weekly limit';
  if (minutes && minutes % 1440 === 0) return `${minutes / 1440}-day limit`;
  return minutes ? `${Math.round(minutes / 60)}-hour limit` : 'Limit';
}

export function meter({ usedPercent, minutes, resetsAt }) {
  const used = Math.min(100, Math.round(usedPercent));
  const level = used >= 100 ? ' full' : used >= 80 ? ' high' : '';
  const name = windowName(minutes);
  const bar = el('progress', { max: 100, value: used });
  bar.setAttribute('aria-label', `${name}, ${used}% used`);
  return el('div', { className: `meter${level}` },
    el('div', {}, el('span', { textContent: name }), el('b', { textContent: `${used}% used` })),
    bar,
    el('small', { textContent: resetsAt ? `Resets ${when(resetsAt)}` : '' }));
}


