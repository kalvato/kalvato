import type { ComponentType } from 'react'
import type { Column, Field, RecordData, Value } from './api'

/** What a control of a plugin receives. */
export type ControlProps = { id: string; field: Field; value: Value; onChange: (value: Value) => void; disabled: boolean; invalid: boolean; describedBy?: string }
export type DisplayProps = { column: Column; record: RecordData; value: Value; full: boolean }

const controls = new Map<string, ComponentType<ControlProps>>()
const displays = new Map<string, ComponentType<DisplayProps>>()

export const registerControl = (name: string, component: ComponentType<ControlProps>) => void controls.set(name, component)
export const registerDisplay = (name: string, component: ComponentType<DisplayProps>) => void displays.set(name, component)
export const controlFor = (name: string) => controls.get(name)
export const displayFor = (name: string) => displays.get(name)
