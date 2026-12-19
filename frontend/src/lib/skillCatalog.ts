import { useQuery } from '@tanstack/react-query';
import { api } from './api';

/** Skill groups (SkillGroups.All / CK_SkillCatalog_Group). */
export const SkillGroupCodes = ['BUSINESS', 'PRODUCT', 'TECHNICAL', 'SERVICE', 'MANAGEMENT', 'SALES', 'SUPPORT', 'OTHER'] as const;

/** A skill of the catalog (sec.SkillCatalog): employee skills, task skills and checklist skills all reference it. */
export interface SkillCatalogItem { code: string; name: string; skillGroup: string; productLine?: string | null; description?: string | null; isActive: boolean; sortOrder: number; holderCount: number }

/** Skill catalog for selects (GET /skills/catalog). */
export function useSkillCatalog(includeInactive = false) {
  return useQuery({ queryKey: ['skills', 'catalog', includeInactive], queryFn: () => api.get<SkillCatalogItem[]>('skills/catalog', { includeInactive }) });
}

/** Options for a skill select: active skills plus the current value when it is inactive (so it still shows). */
export function skillOptions(catalog: SkillCatalogItem[] | undefined, current?: string | null): SkillCatalogItem[] {
  const list = (catalog ?? []).filter((s) => s.isActive || s.code === current);
  if (current && !list.some((s) => s.code === current))
    list.push({ code: current, name: current, skillGroup: 'OTHER', isActive: false, sortOrder: 0, holderCount: 0 });
  return list;
}
