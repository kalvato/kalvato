import type { Schema } from '../api'
import { List } from './List'
import { useAddressState } from './state'

export function ListPage({ schema }: { schema: Schema }) {
  const [state, change] = useAddressState(schema.name)
  return (
    <List
      schema={schema}
      source={`resources/${schema.name}`}
      state={state}
      change={change}
      opens={schema.name}
      heading={<h1 className="font-heading text-2xl font-semibold">{schema.pluralLabel}</h1>}
    />
  )
}
