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
            <div class="alerts-heading">
                <div>
                    <h3>Recent performance alerts</h3>
                    <p>{{ snapshot.alerts.length }} alert{{ snapshot.alerts.length === 1 ? '' : 's' }} in the current window</p>
                </div>
                <span class="alert-count">{{ snapshot.alerts.length }}</span>
            </div>
            <p v-if="snapshot.alerts.length === 0" class="alerts-empty">
                No latency or server-error alerts in the current window.
            </p>
            <cds-table v-else class="alerts-table">
                <cds-table-head>
                    <cds-table-header-row>
                        <cds-table-header-cell class="category-column">Source</cds-table-header-cell>
                        <cds-table-header-cell class="operation-column">Operation</cds-table-header-cell>
                        <cds-table-header-cell class="message-column">Reason</cds-table-header-cell>
                        <cds-table-header-cell class="duration-column">Duration</cds-table-header-cell>
                        <cds-table-header-cell class="time-column">Time</cds-table-header-cell>
                    </cds-table-header-row>
                </cds-table-head>
                <cds-table-body>
                    <cds-table-row v-for="alert in snapshot.alerts.slice(0, 20)"
                        :key="alert.timestamp + alert.operation">
                        <cds-table-cell class="category-column">
                            <cds-tag type="red" size="sm">{{ formatCategory(alert.category) }}</cds-tag>
                        </cds-table-cell>
                        <cds-table-cell class="operation-column">
                            <span class="operation-text" :title="alert.operation">{{ alert.operation }}</span>
                        </cds-table-cell>
                        <cds-table-cell class="message-column">{{ alert.message }}</cds-table-cell>
                        <cds-table-cell class="duration-column">
                            <strong>{{ formatMs(alert.durationMs) }}</strong>
                        </cds-table-cell>
                        <cds-table-cell class="time-column">
                            <time :datetime="alert.timestamp">{{ formatTime(alert.timestamp) }}</time>
                        </cds-table-cell>
                    </cds-table-row>
                </cds-table-body>
            </cds-table>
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
import '@carbon/web-components/es/components/data-table/index.js'
import '@carbon/web-components/es/components/tag/index.js'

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

function formatCategory(value: string): string {
    return value === 'powerbi' ? 'Power BI' : value.toUpperCase()
}

function formatTime(value: string): string {
    return new Intl.DateTimeFormat(undefined, {
        hour: '2-digit',
        minute: '2-digit',
        second: '2-digit'
    }).format(new Date(value))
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

.operations div {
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
    padding: 1rem;
    border: 1px solid var(--cds-border-subtle-01);
    background: var(--cds-layer-01);
}

.alerts-heading {
    display: flex;
    align-items: center;
    justify-content: space-between;
    gap: 1rem;
    margin-bottom: 0.75rem;
}

.alerts-heading h3,
.alerts-heading p {
    margin: 0;
}

.alerts-heading p {
    margin-top: 0.25rem;
    color: var(--cds-text-secondary);
    font-size: 0.875rem;
}

.alert-count {
    min-width: 2rem;
    padding: 0.25rem 0.5rem;
    border-radius: 1rem;
    background: var(--cds-support-error, #da1e28);
    color: white;
    text-align: center;
    font-weight: 600;
}

.alerts-empty {
    margin: 0;
    padding: 1.5rem;
    border: 1px dashed var(--cds-border-subtle-01);
    color: var(--cds-text-secondary);
    text-align: center;
}

.alerts-table {
    display: block;
    width: 100%;
    overflow-x: auto;
}

.alerts-table :deep(table) {
    width: 100%;
    table-layout: fixed;
}

.alerts-table :deep(cds-table-cell),
.alerts-table :deep(cds-table-header-cell) {
    vertical-align: middle;
}

.category-column {
    width: 6rem;
}

.operation-column {
    width: 42%;
}

.message-column {
    width: 28%;
}

.duration-column,
.time-column {
    width: 6.5rem;
    text-align: right;
    white-space: nowrap;
}

.operation-text {
    display: block;
    overflow: hidden;
    color: var(--cds-text-primary);
    font-family: var(--cds-font-mono, monospace);
    font-size: 0.8125rem;
    text-overflow: ellipsis;
    white-space: nowrap;
}

@media (max-width: 768px) {
    .alerts-table {
        margin-inline: -0.5rem;
        width: calc(100% + 1rem);
    }

    .operation-column {
        min-width: 18rem;
    }

    .message-column {
        min-width: 12rem;
    }
}

.error-message {
    margin-top: 1rem;
    padding: 0.75rem;
    background: var(--cds-support-error, #da1e28);
    color: white;
}
</style>
