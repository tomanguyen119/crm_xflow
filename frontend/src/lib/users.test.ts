import { describe, expect, it } from 'vitest';
import { departmentScopeWithoutDepartment, isCustomerRole, keepRolesFor, rolesForUserType, validateUserForm } from './users';

const roles = [
  { code: 'ADMIN', dataScope: 'ALL' }, { code: 'SALES', dataScope: 'OWN' }, { code: 'SALES_MANAGER', dataScope: 'DEPARTMENT' },
  { code: 'CUSTOMER_ADMIN', dataScope: 'CUSTOMER' }, { code: 'CUSTOMER_USER', dataScope: 'CUSTOMER' },
];

describe('user roles by type', () => {
  it('offers only CUSTOMER_* roles to customer accounts and hides them for staff', () => {
    expect(isCustomerRole('customer_user')).toBe(true);
    expect(rolesForUserType(roles, 'CUSTOMER').map((r) => r.code)).toEqual(['CUSTOMER_ADMIN', 'CUSTOMER_USER']);
    expect(rolesForUserType(roles, 'STAFF').map((r) => r.code)).toEqual(['ADMIN', 'SALES', 'SALES_MANAGER']);
    expect(keepRolesFor(['ADMIN', 'CUSTOMER_USER'], 'CUSTOMER')).toEqual(['CUSTOMER_USER']);
  });
  it('warns about DEPARTMENT-scoped roles without a department (staff only)', () => {
    expect(departmentScopeWithoutDepartment(roles, ['SALES_MANAGER', 'SALES'], null, 'STAFF').map((r) => r.code)).toEqual(['SALES_MANAGER']);
    expect(departmentScopeWithoutDepartment(roles, ['SALES_MANAGER'], '3', 'STAFF')).toEqual([]);
    expect(departmentScopeWithoutDepartment(roles, ['SALES'], '', 'STAFF')).toEqual([]);
    expect(departmentScopeWithoutDepartment(roles, ['SALES_MANAGER'], null, 'CUSTOMER')).toEqual([]);
  });
  it('requires a customer for customer accounts and a strong password on create', () => {
    expect(validateUserForm({ email: 'a@b.vn', fullName: 'A', password: 'Abcdef12', userType: 'CUSTOMER', customerId: null }, true)).toEqual({ customerId: 'required' });
    expect(validateUserForm({ email: 'x', fullName: ' ', password: 'short', userType: 'STAFF', customerId: null }, true)).toEqual({ fullName: 'required', email: 'email', password: 'password' });
    expect(validateUserForm({ email: 'a@b.vn', fullName: 'A', userType: 'STAFF', customerId: null }, false)).toEqual({});
  });
});
