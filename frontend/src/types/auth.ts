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
  refreshToken?: string;
  user?: CurrentUser;
  requiresTwoFactor?: boolean;
}
