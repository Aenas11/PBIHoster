import { api } from './api'
import type {
    AppUser,
    DirectorySyncResult,
    DirectorySyncStatus,
    Group,
    UpsertUserRequest
} from '../types/admin'

export const adminService = {
    async searchUsers(term: string = ''): Promise<AppUser[]> {
        const q = term ? `?term=${encodeURIComponent(term)}` : ''
        return api.get<AppUser[]>(`/admin/users${q}`)
    },

    async upsertUser(user: UpsertUserRequest): Promise<void> {
        await api.post('/admin/users', user)
    },

    async deleteUser(username: string): Promise<void> {
        await api.delete(`/admin/users/${encodeURIComponent(username)}`)
    },

    async searchGroups(term: string = ''): Promise<Group[]> {
        const q = term ? `?term=${encodeURIComponent(term)}` : ''
        return api.get<Group[]>(`/admin/groups${q}`)
    },

    async createGroup(group: Group): Promise<Group> {
        return api.post<Group>('/admin/groups', group)
    },

    async updateGroup(group: Group): Promise<void> {
        if (!group.id) throw new Error('Group ID required for update')
        await api.put(`/admin/groups/${group.id}`, group)
    },

    async deleteGroup(id: number): Promise<void> {
        await api.delete(`/admin/groups/${id}`)
    },

    async addGroupMember(groupId: number, username: string): Promise<void> {
        await api.post(`/admin/groups/${groupId}/members`, { username })
    },

    async removeGroupMember(groupId: number, username: string): Promise<void> {
        await api.delete(`/admin/groups/${groupId}/members/${encodeURIComponent(username)}`)
    },

    async syncDirectory(providerId?: string): Promise<DirectorySyncResult[]> {
        const query = providerId ? `?providerId=${encodeURIComponent(providerId)}` : ''
        return api.post<DirectorySyncResult[]>(`/admin/directory-sync${query}`, {})
    },

    async getDirectorySyncStatus(): Promise<DirectorySyncStatus[]> {
        return api.get<DirectorySyncStatus[]>('/admin/directory-sync/status')
    },

    async resetUserMfa(username: string): Promise<void> {
        await api.post(`/admin/users/${encodeURIComponent(username)}/mfa/reset`, {})
    },

    async requireMfaForRole(role: string): Promise<{ updated: number, skipped: number }> {
        return api.post(`/admin/mfa/require-role/${encodeURIComponent(role)}`, {})
    }
}
