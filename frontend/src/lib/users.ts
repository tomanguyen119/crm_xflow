/** User/role rules mirrored from backend Identity/UserService (ResolveRolesAsync, ValidateLinksAsync). */

export type UserType = 'STAFF' | 'CUSTOMER';
export const USER_TYPES: UserType[] = ['STAFF', 'CUSTOMER'];

interface RoleLike { code: string; dataScope?: string | null }

/** CUSTOMER_* roles (CUSTOMER_ADMIN, CUSTOMER_USER) are the only ones a customer account may hold, and staff may not hold them. */
export function isCustomerRole(code: string): boolean {
  return code.toUpperCase().startsWith('CUSTOMER_');
}

export function rolesForUserType<T extends RoleLike>(roles: T[], type: UserType): T[] {
  return roles.filter((r) => isCustomerRole(r.code) === (type === 'CUSTOMER'));
}

/** Drops selected roles that do not fit the user type (after switching STAFF ↔ CUSTOMER). */
export function keepRolesFor(codes: string[], type: UserType): string[] {
  return codes.filter((c) => isCustomerRole(c) === (type === 'CUSTOMER'));
}

/**
 * Roles scoped to DEPARTMENT chosen for a staff user without a department: such a user sees no records.
 * Returns the offending roles (empty when there is nothing to warn about).
 */
export function departmentScopeWithoutDepartment<T extends RoleLike>(roles: T[], selected: string[], departmentId: number | string | null | undefined, type: UserType): T[] {
  if (type !== 'STAFF' || (departmentId !== null && departmentId !== undefined && departmentId !== '')) return [];
  return roles.filter((r) => selected.includes(r.code) && r.dataScope === 'DEPARTMENT');
}

/** Client-side checks before POST/PUT users; keys match the API's field error keys. */
export function validateUserForm(v: { email: string; fullName: string; password?: string; userType: UserType; customerId: number | null }, isNew: boolean): Record<string, 'required' | 'email' | 'password'> {
  const errs: Record<string, 'required' | 'email' | 'password'> = {};
  if (!v.fullName.trim()) errs.fullName = 'required';
  if (!/^\S+@\S+\.\S+$/.test(v.email.trim())) errs.email = 'email';
  if (isNew && !strongPassword(v.password ?? '')) errs.password = 'password';
  if (v.userType === 'CUSTOMER' && !v.customerId) errs.customerId = 'required';
  return errs;
}

export const strongPassword = (p: string) => p.length >= 8 && /[A-Z]/.test(p) && /[a-z]/.test(p) && /\d/.test(p);
