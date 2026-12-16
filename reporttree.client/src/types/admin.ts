export interface AppUser {
    id?: number
    username: string
    roles?: string[]
    groups?: string[]
    password?: string // Only for creation/update
    mfaEnabled?: boolean
    mfaRequired?: boolean
}

export interface Group {
    id?: number
    name: string
    description?: string
    members?: string[]
}

export interface UpsertUserRequest {
    username: string
    password?: string
    roles?: string[]
    groups?: string[]
    mfaRequired?: boolean
}

export interface DirectorySyncResult {
    providerId: string
    success: boolean
    groupsUpdated: number
    usersAffected: number
    error?: string
}

export interface DirectorySyncStatus {
    providerId: string
    running: boolean
    lastStartedUtc?: string
    lastCompletedUtc?: string
    lastSucceededUtc?: string
    lastError?: string
    groupsUpdated: number
    usersAffected: number
}
