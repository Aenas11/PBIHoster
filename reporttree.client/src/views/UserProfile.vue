<script setup lang="ts">
import { ref, onMounted } from 'vue'
import { api } from '../services/api'
import { useToastStore } from '../stores/toast'
import { User20, Password20 } from '@carbon/icons-vue'
import QRCode from 'qrcode'
import '@carbon/web-components/es/components/button/index.js'
import '@carbon/web-components/es/components/text-input/index.js'
import '@carbon/web-components/es/components/modal/index.js'
import '@carbon/web-components/es/components/tile/index.js'
import '@carbon/web-components/es/components/tag/index.js'

interface UserProfile {
    username: string
    email: string
    roles: string[]
    groups: string[]
    mfaEnabled: boolean
    mfaRequired: boolean
}

const toastStore = useToastStore()
const profile = ref<UserProfile | null>(null)
const loading = ref(false)
const showPasswordModal = ref(false)
const showMfaModal = ref(false)
const showDisableMfaModal = ref(false)
const mfaSetup = ref<{ secret: string, provisioningUri: string } | null>(null)
const mfaQrCode = ref('')
const mfaCode = ref('')
const recoveryCodes = ref<string[]>([])

const passwordForm = ref({
    currentPassword: '',
    newPassword: '',
    confirmPassword: ''
})

const profileForm = ref({
    email: ''
})

async function loadProfile() {
    loading.value = true
    try {
        profile.value = await api.get<UserProfile>('/profile')
        profileForm.value.email = profile.value.email
    } catch (error) {
        console.error('Failed to load profile:', error)
    } finally {
        loading.value = false
    }
}

async function updateProfile() {
    try {
        await api.put('/profile', { email: profileForm.value.email })
        toastStore.success('Success', 'Profile updated successfully')
        await loadProfile()
    } catch (error) {
        console.error('Failed to update profile:', error)
    }
}

async function changePassword() {
    if (passwordForm.value.newPassword !== passwordForm.value.confirmPassword) {
        toastStore.error('Error', 'Passwords do not match')
        return
    }

    if (passwordForm.value.newPassword.length < 6) {
        toastStore.error('Error', 'Password must be at least 6 characters')
        return
    }

    try {
        await api.post('/profile/change-password', {
            currentPassword: passwordForm.value.currentPassword,
            newPassword: passwordForm.value.newPassword
        })
        toastStore.success('Success', 'Password changed successfully')
        showPasswordModal.value = false
        passwordForm.value = {
            currentPassword: '',
            newPassword: '',
            confirmPassword: ''
        }
    } catch (error) {
        console.error('Failed to change password:', error)
    }
}

function onEmailInput(e: Event) { profileForm.value.email = (e.target as HTMLInputElement).value }
function onCurrentPasswordInput(e: Event) { passwordForm.value.currentPassword = (e.target as HTMLInputElement).value }
function onNewPasswordInput(e: Event) { passwordForm.value.newPassword = (e.target as HTMLInputElement).value }
function onConfirmPasswordInput(e: Event) { passwordForm.value.confirmPassword = (e.target as HTMLInputElement).value }

async function beginMfaSetup() {
    try {
        mfaSetup.value = await api.post('/profile/mfa/setup', {})
        mfaQrCode.value = await QRCode.toDataURL(mfaSetup.value!.provisioningUri, {
            errorCorrectionLevel: 'M',
            margin: 1
        })
        showMfaModal.value = true
    } catch (error) {
        console.error('Failed to begin MFA setup:', error)
        toastStore.error('Error', 'Failed to start MFA setup')
    }
}

async function confirmMfaSetup() {
    try {
        const result = await api.post<{ recoveryCodes: string[] }>('/profile/mfa/confirm', {
            code: mfaCode.value
        })
        recoveryCodes.value = result.recoveryCodes
        mfaCode.value = ''
        await loadProfile()
        toastStore.success('Success', 'Multi-factor authentication enabled')
    } catch (error) {
        toastStore.error('Error', 'The verification code is invalid')
    }
}

async function disableMfa() {
    try {
        await api.post('/profile/mfa/disable', { code: mfaCode.value })
        showDisableMfaModal.value = false
        mfaCode.value = ''
        await loadProfile()
        toastStore.success('Success', 'Multi-factor authentication disabled')
    } catch (error) {
        toastStore.error('Error', 'Could not disable MFA')
    }
}

async function copyRecoveryCodes() {
    await navigator.clipboard.writeText(recoveryCodes.value.join('\n'))
    toastStore.success('Copied', 'Recovery codes copied to clipboard')
}

onMounted(() => {
    loadProfile()
})
</script>

<template>
    <div class="user-profile">
        <h2>User Profile</h2>

        <div v-if="loading">Loading...</div>
        <div v-else-if="profile" class="profile-content">
            <cds-tile class="profile-card">
                <div class="profile-header">
                    <div class="avatar">
                        <User20 />
                    </div>
                    <div class="user-info">
                        <h3>{{ profile.username }}</h3>
                        <div class="roles">
                            <cds-tag v-for="role in profile.roles" :key="role" type="blue">{{ role }}</cds-tag>
                        </div>
                    </div>
                </div>

                <div class="profile-section">
                    <h4>Email</h4>
                    <cds-text-input label="Email Address" :value="profileForm.email" @input="onEmailInput"
                        placeholder="your.email@example.com"></cds-text-input>
                    <br />
                    <cds-button @click="updateProfile">Update Email</cds-button>
                </div>

                <div class="profile-section">
                    <h4>Groups</h4>
                    <div v-if="profile.groups.length > 0" class="groups">
                        <cds-tag v-for="group in profile.groups" :key="group" type="green">{{ group }}</cds-tag>
                    </div>
                    <p v-else class="no-data">Not a member of any groups</p>
                </div>

                <div class="profile-section">
                    <h4>Security</h4>
                    <cds-button kind="secondary" @click="showPasswordModal = true">
                        <Password20 slot="icon" />
                        Change Password
                    </cds-button>
                    <div class="mfa-status">
                        <strong>Multi-factor authentication</strong>
                        <p>
                            {{ profile.mfaEnabled ? (profile.mfaRequired ? 'Enabled and required' : 'Enabled') : 'Not enabled' }}
                        </p>
                        <cds-button v-if="!profile.mfaEnabled" kind="secondary" @click="beginMfaSetup">
                            Set up authenticator
                        </cds-button>
                        <cds-button v-else kind="danger-ghost" :disabled="profile.mfaRequired"
                            @click="showDisableMfaModal = true">
                            Disable MFA
                        </cds-button>
                        <p v-if="profile.mfaRequired" class="security-note">
                            An administrator requires MFA for this account.
                        </p>
                    </div>
                </div>
            </cds-tile>
        </div>

        <cds-modal :open="showPasswordModal" @cds-modal-closed="showPasswordModal = false">
            <cds-modal-header>
                <cds-modal-close-button></cds-modal-close-button>
                <cds-modal-label>Security</cds-modal-label>
                <cds-modal-heading>Change Password</cds-modal-heading>
            </cds-modal-header>
            <cds-modal-body>
                <cds-text-input label="Current Password" type="password" :value="passwordForm.currentPassword"
                    @input="onCurrentPasswordInput" placeholder="Enter current password"></cds-text-input>
                <br />
                <cds-text-input label="New Password" type="password" :value="passwordForm.newPassword"
                    @input="onNewPasswordInput" placeholder="Enter new password"></cds-text-input>
                <br />
                <cds-text-input label="Confirm New Password" type="password" :value="passwordForm.confirmPassword"
                    @input="onConfirmPasswordInput" placeholder="Confirm new password"></cds-text-input>
            </cds-modal-body>
            <cds-modal-footer>
                <cds-modal-footer-button kind="secondary"
                    @click="showPasswordModal = false">Cancel</cds-modal-footer-button>
                <cds-modal-footer-button kind="primary" @click="changePassword">Change
                    Password</cds-modal-footer-button>
            </cds-modal-footer>
        </cds-modal>

        <cds-modal :open="showMfaModal" @cds-modal-closed="showMfaModal = false">
            <cds-modal-header>
                <cds-modal-close-button></cds-modal-close-button>
                <cds-modal-label>Security</cds-modal-label>
                <cds-modal-heading>Set up multi-factor authentication</cds-modal-heading>
            </cds-modal-header>
            <cds-modal-body>
                <div v-if="recoveryCodes.length === 0 && mfaSetup">
                    <p>Scan this code with your authenticator app, then enter the generated six-digit code.</p>
                    <img v-if="mfaQrCode" :src="mfaQrCode" class="mfa-qr" alt="Authenticator setup QR code" />
                    <p>Manual setup key: <code>{{ mfaSetup.secret }}</code></p>
                    <cds-text-input label="Verification code" :value="mfaCode"
                        @input="mfaCode = ($event.target as HTMLInputElement).value"
                        placeholder="000000"></cds-text-input>
                    <cds-button @click="confirmMfaSetup" :disabled="mfaCode.length < 6">Verify and enable</cds-button>
                </div>
                <div v-else class="recovery-codes">
                    <h4>Save these recovery codes</h4>
                    <p>Each code can be used once if you cannot access your authenticator.</p>
                    <code v-for="code in recoveryCodes" :key="code">{{ code }}</code>
                    <cds-button kind="secondary" @click="copyRecoveryCodes">Copy recovery codes</cds-button>
                </div>
            </cds-modal-body>
            <cds-modal-footer>
                <cds-modal-footer-button kind="primary" @click="showMfaModal = false">
                    {{ recoveryCodes.length > 0 ? 'I saved my recovery codes' : 'Close' }}
                </cds-modal-footer-button>
            </cds-modal-footer>
        </cds-modal>

        <cds-modal :open="showDisableMfaModal" @cds-modal-closed="showDisableMfaModal = false">
            <cds-modal-header>
                <cds-modal-close-button></cds-modal-close-button>
                <cds-modal-label>Security</cds-modal-label>
                <cds-modal-heading>Disable multi-factor authentication</cds-modal-heading>
            </cds-modal-header>
            <cds-modal-body>
                <cds-text-input label="Authenticator or recovery code" :value="mfaCode"
                    @input="mfaCode = ($event.target as HTMLInputElement).value"
                    placeholder="Enter verification code"></cds-text-input>
            </cds-modal-body>
            <cds-modal-footer>
                <cds-modal-footer-button kind="secondary" @click="showDisableMfaModal = false">Cancel</cds-modal-footer-button>
                <cds-modal-footer-button kind="danger" @click="disableMfa" :disabled="!mfaCode">
                    Disable MFA
                </cds-modal-footer-button>
            </cds-modal-footer>
        </cds-modal>
    </div>
</template>

<style scoped lang="scss">
.user-profile {
    padding: 2rem;
    max-width: 800px;

    h2 {
        margin-bottom: 2rem;
        font-size: 1.5rem;
        color: var(--cds-text-primary);
    }
}

.profile-content {
    display: flex;
    flex-direction: column;
    gap: 1rem;
}

.profile-card {
    padding: 2rem;
}

.profile-header {
    display: flex;
    align-items: center;
    gap: 1.5rem;
    margin-bottom: 2rem;
    padding-bottom: 2rem;
    border-bottom: 1px solid var(--cds-border-subtle-01);
}

.avatar {
    width: 64px;
    height: 64px;
    background: var(--cds-layer-accent-01);
    border-radius: 50%;
    display: flex;
    align-items: center;
    justify-content: center;

    svg {
        width: 32px;
        height: 32px;
        color: var(--cds-icon-primary);
    }
}

.user-info {
    h3 {
        margin: 0 0 0.5rem 0;
        font-size: 1.25rem;
        color: var(--cds-text-primary);
    }
}

.roles {
    display: flex;
    gap: 0.5rem;
    flex-wrap: wrap;
}

.profile-section {
    margin-bottom: 2rem;

    h4 {
        margin: 0 0 1rem 0;
        font-size: 1rem;
        color: var(--cds-text-primary);
    }
}

.groups {
    display: flex;
    gap: 0.5rem;
    flex-wrap: wrap;
}

.mfa-status {
    margin-top: 1rem;

    p {
        margin: 0.5rem 0;
    }
}

.mfa-qr {
    display: block;
    width: 200px;
    height: 200px;
    margin: 1rem auto;
}

.recovery-codes {
    display: grid;
    gap: 0.5rem;

    code {
        padding: 0.35rem;
        background: var(--cds-layer-02);
    }
}

.security-note {
    color: var(--cds-text-secondary);
}

.no-data {
    color: var(--cds-text-secondary);
    font-style: italic;
}
</style>
