<template>
    <div class="panel users-manager">
        <h2>Users</h2>
        <div class="controls">
            <cds-text-input :value="term" @input="(e: Event) => (term = (e.target as HTMLInputElement).value)"
                label="Search" placeholder="Search users" :disabled="loading"></cds-text-input>
            <div class="control-actions">
                <cds-button kind="primary" @click="search" :disabled="loading">
                    {{ loading ? 'Loading...' : 'Search' }}
                </cds-button>
                <cds-button kind="ghost" @click="openCreate" :disabled="loading">Create User</cds-button>
                <cds-button kind="tertiary" @click="requireAdminMfa" :disabled="loading">
                    Require MFA for enrolled Admins
                </cds-button>
            </div>
        </div>

        <cds-table v-if="users.length > 0" class="users-table">
            <cds-table-head>
                <cds-table-header-row>
                    <cds-table-header-cell>Username</cds-table-header-cell>
                    <cds-table-header-cell>Roles</cds-table-header-cell>
                    <cds-table-header-cell>Groups</cds-table-header-cell>
                    <cds-table-header-cell>MFA</cds-table-header-cell>
                    <cds-table-header-cell>Actions</cds-table-header-cell>
                </cds-table-header-row>
            </cds-table-head>
            <cds-table-body>
                <cds-table-row v-for="u in users" :key="u.id">
                    <cds-table-cell>{{ u.username }}</cds-table-cell>
                    <cds-table-cell>{{ (u.roles || []).join(', ') || 'None' }}</cds-table-cell>
                    <cds-table-cell>{{ (u.groups || []).join(', ') || 'None' }}</cds-table-cell>
                    <cds-table-cell>{{ u.mfaEnabled ? (u.mfaRequired ? 'Required' : 'Enabled') : 'Off' }}</cds-table-cell>
                    <cds-table-cell>
                        <cds-button size="sm" kind="ghost" @click="editUser(u)" :disabled="loading">Edit</cds-button>
                        <cds-button size="sm" kind="danger-ghost" @click="deleteUser(u.username)"
                            :disabled="loading">Delete</cds-button>
                    </cds-table-cell>
                </cds-table-row>
            </cds-table-body>
        </cds-table>

        <div v-else-if="!loading" class="empty-state">No users found</div>

        <cds-modal :open="showModal" @cds-modal-closed="showModal = false">
            <cds-modal-header>
                <cds-modal-close-button></cds-modal-close-button>
                <cds-modal-label>User</cds-modal-label>
                <cds-modal-heading>{{ editing ? 'Edit' : 'Create' }} User</cds-modal-heading>
            </cds-modal-header>
            <cds-modal-body>
                <div v-if="error" class="error-message">{{ error }}</div>
                <cds-text-input label="Username" :value="form.username" @input="onUsernameInput"
                    :disabled="loading || editing"></cds-text-input>
                <cds-text-input label="Password" type="password" :value="form.password" @input="onPasswordInput"
                    :disabled="loading"
                    :helper-text="editing ? 'Leave blank to keep current password' : ''"></cds-text-input>
                <cds-text-input label="Roles (comma separated)" :value="form.rolesText" @input="onRolesInput"
                    :disabled="loading" placeholder="e.g., Admin, Editor, Viewer"></cds-text-input>
                <cds-text-input label="Groups (comma separated)" :value="form.groupsText" @input="onGroupsInput"
                    :disabled="loading" placeholder="e.g., Finance, IT, Sales"></cds-text-input>
                <cds-toggle :checked="form.mfaRequired" :disabled="loading || !form.mfaEnabled"
                    @cds-toggle-changed="onMfaRequiredChanged">
                    Require MFA for this user
                </cds-toggle>
                <cds-button v-if="editing && form.mfaEnabled" size="sm" kind="danger-ghost"
                    @click="resetMfa" :disabled="loading">
                    Reset MFA enrollment
                </cds-button>
            </cds-modal-body>
            <cds-modal-footer>
                <cds-modal-footer-button kind="secondary" @click="showModal = false"
                    :disabled="loading">Cancel</cds-modal-footer-button>
                <cds-modal-footer-button kind="primary" @click="save" :disabled="loading || !form.username">
                    {{ loading ? 'Saving...' : 'Save' }}
                </cds-modal-footer-button>
            </cds-modal-footer>
        </cds-modal>
    </div>
</template>

<script setup lang="ts">
import { ref, reactive } from 'vue'
import { adminService } from '@/services/adminService'
import type { AppUser } from '@/types/admin'

import '@carbon/web-components/es/components/button/index.js'
import '@carbon/web-components/es/components/text-input/index.js'
import '@carbon/web-components/es/components/modal/index.js'
import '@carbon/web-components/es/components/data-table/index.js'
import '@carbon/web-components/es/components/toggle/index.js'

const term = ref('')
const users = ref<AppUser[]>([])
const showModal = ref(false)
const editing = ref(false)
const loading = ref(false)
const error = ref<string | null>(null)

const form = reactive({
    username: '',
    password: '',
    rolesText: '',
    groupsText: '',
    mfaEnabled: false,
    mfaRequired: false
})

function onUsernameInput(e: Event) { form.username = (e.target as HTMLInputElement).value }
function onPasswordInput(e: Event) { form.password = (e.target as HTMLInputElement).value }
function onRolesInput(e: Event) { form.rolesText = (e.target as HTMLInputElement).value }
function onGroupsInput(e: Event) { form.groupsText = (e.target as HTMLInputElement).value }
function onMfaRequiredChanged(e: CustomEvent) {
    form.mfaRequired = Boolean(e.detail?.checked ?? e.detail?.value)
}

async function search() {
    try {
        loading.value = true
        error.value = null
        users.value = await adminService.searchUsers(term.value)
    } catch (err) {
        error.value = err instanceof Error ? err.message : 'Failed to search users'
        console.error('Error searching users:', err)
    } finally {
        loading.value = false
    }
}

function openCreate() {
    editing.value = false
    form.username = ''
    form.password = ''
    form.rolesText = ''
    form.groupsText = ''
    form.mfaEnabled = false
    form.mfaRequired = false
    error.value = null
    showModal.value = true
}

function editUser(u: AppUser) {
    editing.value = true
    form.username = u.username
    form.password = ''
    form.rolesText = (u.roles || []).join(', ')
    form.groupsText = (u.groups || []).join(', ')
    form.mfaEnabled = Boolean(u.mfaEnabled)
    form.mfaRequired = Boolean(u.mfaRequired)
    error.value = null
    showModal.value = true
}

async function save() {
    try {
        loading.value = true
        error.value = null

        const payload = {
            username: form.username,
            roles: form.rolesText ? form.rolesText.split(',').map((s: string) => s.trim()).filter(Boolean) : [],
            groups: form.groupsText ? form.groupsText.split(',').map((s: string) => s.trim()).filter(Boolean) : [],
            password: form.password || undefined,
            mfaRequired: form.mfaRequired
        }

        await adminService.upsertUser(payload)
        await search()
        showModal.value = false
    } catch (err) {
        error.value = err instanceof Error ? err.message : 'Failed to save user'
        console.error('Error saving user:', err)
    } finally {
        loading.value = false
    }
}

async function resetMfa() {
    if (!confirm(`Reset MFA for "${form.username}"? They will need to enroll again.`)) return
    try {
        loading.value = true
        await adminService.resetUserMfa(form.username)
        form.mfaEnabled = false
        form.mfaRequired = false
        await search()
    } catch (err) {
        error.value = err instanceof Error ? err.message : 'Failed to reset MFA'
    } finally {
        loading.value = false
    }
}

async function requireAdminMfa() {
    if (!confirm('Require MFA for every enrolled Admin user? Unenrolled users will be skipped.')) return
    try {
        loading.value = true
        const result = await adminService.requireMfaForRole('Admin')
        await search()
        error.value = `Updated ${result.updated} admin account(s); skipped ${result.skipped} without MFA.`
    } catch (err) {
        error.value = err instanceof Error ? err.message : 'Failed to require MFA for Admin users'
    } finally {
        loading.value = false
    }
}

async function deleteUser(username?: string) {
    if (!username) return
    if (!confirm(`Delete user "${username}"?`)) return

    try {
        loading.value = true
        error.value = null
        await adminService.deleteUser(username)
        await search()
    } catch (err) {
        error.value = err instanceof Error ? err.message : 'Failed to delete user'
        console.error('Error deleting user:', err)
    } finally {
        loading.value = false
    }
}

// Initial load
search()
</script>

<style scoped>
.panel {
    padding: 12px;
    border: 1px solid #ddd;
    border-radius: 6px;
    width: min(720px, 100%);
    box-sizing: border-box;
}

.controls {
    display: flex;
    flex-wrap: wrap;
    gap: 0.75rem;
    align-items: flex-end;
    margin-bottom: 0.5rem;
}

.controls > cds-text-input {
    flex: 1 1 240px;
}

.control-actions {
    display: flex;
    flex-wrap: wrap;
    gap: 0.5rem;
    align-items: flex-end;
}

.control-actions cds-button,
.controls cds-button {
    margin-bottom: 0;
}

.users-table {
    display: block;
    width: 100%;
    margin-top: 0.75rem;
    overflow-x: auto;
}

.error-message {
    background-color: var(--cds-support-error, #da1e28);
    color: white;
    padding: 8px 12px;
    border-radius: 4px;
    margin-bottom: 12px;
}

.empty-state {
    padding: 24px;
    text-align: center;
    color: var(--cds-text-02, #525252);
}
</style>
