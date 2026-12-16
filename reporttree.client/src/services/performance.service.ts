import { api } from './api'

export interface PerformanceOperation {
    operation: string
    count: number
    averageMs: number
    maxMs: number
}

export interface PerformanceSeries {
    count: number
    averageMs: number
    p95Ms: number
    maxMs: number
    errorCount: number
    operations: PerformanceOperation[]
}

export interface PerformanceAlert {
    timestamp: string
    category: string
    operation: string
    durationMs: number
    statusCode: number
    message: string
}

export interface PerformanceSnapshot {
    capturedAt: string
    api: PerformanceSeries
    powerBi: PerformanceSeries
    database: PerformanceSeries
    alerts: PerformanceAlert[]
}

export interface ProcessPerformance {
    processorTimeMs: number
    workingSetBytes: number
    managedMemoryBytes: number
    diskUsedBytes: number
    diskTotalBytes: number
    uptime: string
}

export async function getPerformanceSnapshot(): Promise<PerformanceSnapshot> {
    return api.get<PerformanceSnapshot>('/admin/performance')
}

export async function getProcessPerformance(): Promise<ProcessPerformance> {
    return api.get<ProcessPerformance>('/admin/performance/process')
}
