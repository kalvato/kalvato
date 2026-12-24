// A component of this shop. It needs no build step.
const { React, registerWidget } = window.Kalvato
const h = React.createElement

registerWidget('goal', ({ data }) => {
  const part = Math.min(1, data.reached / data.goal)
  return h('div', { style: { marginTop: 12 } },
    h('p', null, `${data.reached} of ${data.goal} orders`),
    h('div', { style: { height: 8, marginTop: 8, borderRadius: 4, background: 'var(--kv-hover)' } },
      h('div', { style: { width: `${part * 100}%`, height: '100%', borderRadius: 4, background: 'var(--kv-accent)' } })))
})
