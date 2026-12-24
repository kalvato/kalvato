// A component of this shop. It needs no build step.
const { React, registerWidget, t } = window.Kalvato
const h = React.createElement

registerWidget('goal', ({ data }) => {
  const part = Math.min(1, data.reached / data.goal)
  return h('div', { style: { marginTop: 12 } },
    h('p', null, t('{count} of {goal} orders', { count: data.reached.toLocaleString(document.documentElement.lang), goal: data.goal.toLocaleString(document.documentElement.lang) })),
    h('div', { style: { height: 8, marginTop: 8, borderRadius: 4, background: 'var(--kv-hover)' } },
      h('div', { style: { width: `${part * 100}%`, height: '100%', borderRadius: 4, background: 'var(--kv-accent)' } })))
})
