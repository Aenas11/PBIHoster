<template>
    <section class="panel performance-dashboard">
        <div class="header">
            <div>
                <h2>Performance Monitoring</h2>
                <p>Rolling 60-minute latency, errors, infrastructure, and alerts.</p>
            </div>
            <cds-button kind="primary" size="sm" :disabled="loading" @click="load">
                {{ loading ? 'Loading...' : 'Refresh' }}
            </cds-button>
        </div>

        <div v-if="error" class="error-message">{{ error }}</div>

        <div v-if="process" class="process-grid">
            <article>
                <span>Working set</span>
                <strong>{{ formatBytes(process.workingSetBytes) }}</strong>
            </article>
            <article>
                <span>Managed memory</span>
                <strong>{{ formatBytes(process.managedMemoryBytes) }}</strong>
            </article>
            <article>
                <span>Disk used</span>
                <strong>{{ formatBytes(process.diskUsedBytes) }} / {{ formatBytes(process.diskTotalBytes) }}</strong>
            </article>
            <article>
                <span>Process uptime</span>
                <strong>{{ formatUptime(process.uptime) }}</strong>
            </article>
        </div>

        <div v-if="snapshot" class="series-grid">
            <article v-for="series in seriesList" :key="series.key"
                :class="['series-card', { warning: series.data.errorCount > 0 || series.data.p95Ms > 2000 }]">
                <h3>{{ series.label }}</h3>
                <dl>
                    <div><dt>Requests</dt><dd>{{ series.data.count }}</dd></div>
                    <div><dt>Average</dt><dd>{{ formatMs(series.data.averageMs) }}</dd></div>
                    <div><dt>P95</dt><dd>{{ formatMs(series.data.p95Ms) }}</dd></div>
                    <div><dt>Maximum</dt><dd>{{ formatMs(series.data.maxMs) }}</dd></div>
                    <div><dt>Errors</dt><dd>{{ series.data.errorCount }}</dd></div>
                </dl>
                <div class="operations">
                    <div v-for="operation in series.data.operations" :key="operation.operation">
                        <span>{{ operation.operation }}</span>
                        <strong>{{ operation.count }} · {{ formatMs(operation.averageMs) }}</strong>
                    </div>
                </div>
            </article>
        </div>

        <section v-if="snapshot" class="alerts">
            <h3>Recent performance alerts</h3>
            <p v-if="snapshot.alerts.length === 0">No latency or server-error alerts in the current window.</p>
            <div v-for="alert in snapshot.alerts.slice(0, 20)" :key="alert.timestamp + alert.operation"
                class="alert-row">
                <span class="alert-category">{{ alert.category }}</span>
                <span>{{ alert.operation }}</span>
                <span>{{ alert.message }}</span>
                <strong>{{ formatMs(alert.durationMs) }}</strong>
                <time>{{ new Date(alert.timestamp).toLocaleTimeString() }}</time>
            </div>
        </section>
    </section>
</template>

<script setup lang="ts">
import { computed, onMounted, ref } from 'vue'
import {
    getPerformanceSnapshot,
    getProcessPerformance,
    type PerformanceSnapshot,
    type ProcessPerformance
} from '@/services/performance.service'
import '@carbon/web-components/es/components/button/index.js'

const loading = ref(false)
const error = ref('')
const snapshot = ref<PerformanceSnapshot | null>(null)
const process = ref<ProcessPerformance | null>(null)

const seriesList = computed(() => snapshot.value ? [
    { key: 'api', label: 'API requests', data: snapshot.value.api },
    { key: 'powerbi', label: 'Power BI operations', data: snapshot.value.powerBi },
    { key: 'database', label: 'Database commands', data: snapshot.value.database }
] : [])

function formatMs(value: number): string {
    return value >= 1000 ? `${(value / 1000).toFixed(2)} s` : `${value.toFixed(0)} ms`
}

function formatBytes(value: number): string {
    const units = ['B', 'KB', 'MB', 'GB', 'TB']
    let amount = value
    let unit = 0
    while (amount >= 1024 && unit < units.length - 1) {
        amount /= 1024
        unit++
    }
    return `${amount.toFixed(unit === 0 ? 0 : 1)} ${units[unit]}`
}

function formatUptime(value: string): string {
    const match = value.match(/^(?:(\d+)\.)?(\d+):(\d+):(\d+)/)
    if (!match) return value
    const days = Number(match[1] || 0)
    const hours = Number(match[2])
    const minutes = Number(match[3])
    return days > 0 ? `${days}d ${hours}h` : `${hours}h ${minutes}m`
}

async function load() {
    loading.value = true
    error.value = ''
    try {
        const [nextSnapshot, nextProcess] = await Promise.all([
            getPerformanceSnapshot(),
            getProcessPerformance()
        ])
        snapshot.value = nextSnapshot
        process.value = nextProcess
    } catch (err) {
        error.value = err instanceof Error ? err.message : 'Failed to load performance data'
    } finally {
        loading.value = false
    }
}

onMounted(load)
</script>

<style scoped>
.performance-dashboard {
    width: min(100%, 1100px);
    padding: 1rem;
}

.header {
    display: flex;
    align-items: flex-start;
    justify-content: space-between;
    gap: 1rem;
}

.header p {
    color: var(--cds-text-secondary);
}

.process-grid, .series-grid {
    display: grid;
    grid-template-columns: repeat(auto-fit, minmax(220px, 1fr));
    gap: 1rem;
    margin-top: 1rem;
}

.process-grid article, .series-card {
    padding: 1rem;
    border: 1px solid var(--cds-border-subtle-01);
    background: var(--cds-layer-01);
}

.process-grid article span, .process-grid article strong {
    display: block;
}

.process-grid article strong {
    margin-top: 0.35rem;
    font-size: 1.25rem;
}

.series-card.warning {
    border-left: 4px solid var(--cds-support-warning, #f1c21b);
}

dl {
    display: grid;
    grid-template-columns: repeat(2, 1fr);
    gap: 0.5rem;
}

dl div {
    display: flex;
    justify-content: space-between;
    gap: 0.5rem;
}

dd {
    margin: 0;
    font-weight: 600;
}

.operations {
    margin-top: 1rem;
    border-top: 1px solid var(--cds-border-subtle-01);
}

.operations div, .alert-row {
    display: grid;
    grid-template-columns: minmax(0, 1fr) auto;
    gap: 0.75rem;
    padding: 0.5rem 0;
}

.operations span {
    overflow: hidden;
    text-overflow: ellipsis;
    white-space: nowrap;
}

.alerts {
    margin-top: 1.5rem;
}

.alert-row {
    grid-template-columns: 80px minmax(120px, 1fr) minmax(160px, 2fr) auto auto;
    border-top: 1px solid var(--cds-border-subtle-01);
}

.alert-category {
    color: var(--cds-support-error);
    text-transform: uppercase;
}

.error-message {
    margin-top: 1rem;
    padding: 0.75rem;
    background: var(--cds-support-error, #da1e28);
    color: white;
}
</style>
