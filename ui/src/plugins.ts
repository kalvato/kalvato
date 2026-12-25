import { createElement, Fragment, useSyncExternalStore, type ComponentType } from 'react'
import * as React from 'react'
import { request, type Column, type Field, type RecordData, type Value } from './api'
import { navigate } from './lib/router'
import { t } from './lib/text'
import { toast } from './ui/toast'

/** What a control of a plugin receives. */
export type ControlProps = { id: string; field: Field; value: Value; onChange: (value: Value) => void; disabled: boolean; invalid: boolean; describedBy?: string }
export type DisplayProps = { column: Column; record: RecordData; value: Value; full: boolean }
export type WidgetProps = { title: string; data: unknown }
export type PageProps = { title: string; data: unknown }
/** Where a plugin can add something of its own. */
export type SlotName = 'menu.top' | 'menu.bottom' | 'dashboard.top' | 'list.top' | 'record.top' | 'record.bottom'
export type SlotProps = { resource?: string; record?: RecordData }

type Kinds = { control: ControlProps; display: DisplayProps; widget: WidgetProps; page: PageProps; slot: SlotProps }

const components = new Map<string, ComponentType<never>[]>()
const listeners = new Set<() => void>()
const none: ComponentType<never>[] = []

function add<K extends keyof Kinds>(kind: K, name: string, component: ComponentType<Kinds[K]>, keep = false) {
  const key = `${kind}:${name}`
  if (!keep && components.has(key) && components.get(key)![0] !== component) {
    console.warn(`Kalvato: two scripts registered a ${kind} called "${name}". The last one is used. Put the name of your plugin in front of it, such as "my-plugin-${name}".`)
  }
  components.set(key, [...(keep ? components.get(key) ?? [] : []), component as ComponentType<never>])
  listeners.forEach((listener) => listener())
}

/** Scripts can load after the first page was drawn, so pages listen for new components. */
function useComponents<K extends keyof Kinds>(kind: K, name: string) {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener)
      return () => listeners.delete(listener)
    },
    () => components.get(`${kind}:${name}`) ?? none,
  ) as ComponentType<Kinds[K]>[]
}

export const useControl = (name: string) => useComponents('control', name)[0]
export const useDisplay = (name: string) => useComponents('display', name)[0]
export const useWidget = (name: string) => useComponents('widget', name)[0]
export const usePage = (name: string) => useComponents('page', name)[0]

export function Slot({ name, ...props }: { name: SlotName } & SlotProps) {
  return createElement(Fragment, null, ...useComponents('slot', name).map((component, index) => createElement(component, { ...props, key: index })))
}

/** What scripts of the app and of plugins can use. */
const api = {
  React,
  registerControl: (name: string, component: ComponentType<ControlProps>) => add('control', name, component),
  registerDisplay: (name: string, component: ComponentType<DisplayProps>) => add('display', name, component),
  registerWidget: (name: string, component: ComponentType<WidgetProps>) => add('widget', name, component),
  registerPage: (name: string, component: ComponentType<PageProps>) => add('page', name, component),
  registerSlot: (name: SlotName, component: ComponentType<SlotProps>) => add('slot', name, component, true),
  request,
  navigate,
  toast,
  t,
}

export type KalvatoApi = typeof api

Object.assign(window, { Kalvato: api })
