import type { ComponentType, LazyExoticComponent } from 'react';
import { useLocation } from 'react-router-dom';

/**
 * Remounts a list page when only its query string changes (e.g. menu "Tickets" → "Support history" = `/tickets?status=CLOSED`),
 * so filters seeded from the URL on mount follow the menu entry instead of keeping the previous entry's state.
 * Use only for pages that never write their own query string.
 */
export function keyedBySearch(Page: LazyExoticComponent<ComponentType> | ComponentType) {
  return function KeyedBySearch() {
    const { search } = useLocation();
    return <Page key={search} />;
  };
}
