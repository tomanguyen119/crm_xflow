export interface CurrentUser {
  id: number;
  email: string;
  fullName: string;
  userType: string;
  customerId?: number | null;
  roles: string[];
  permissions: string[];
  dataScope?: string;
  preferredLanguage?: string;
  twoFactorEnabled?: boolean;
}

export interface LoginResponse {
  accessToken?: string;
  expiresAt?: string;
  /** Deprecated (one release): the refresh token is an HttpOnly cookie. */
  refreshToken?: string;
  /** Double-submit CSRF token for auth/refresh and auth/logout. */
  csrfToken?: string;
  user?: CurrentUser;
  requiresTwoFactor?: boolean;
}
