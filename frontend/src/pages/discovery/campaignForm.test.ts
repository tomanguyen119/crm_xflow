import { describe, expect, it } from 'vitest';
import contract from './campaign-request.contract.json';
import { buildCampaignBody, campaignToForm, emptyCampaignForm, splitList, validateCampaign, websiteDomain, type CampaignDto, type CampaignForm } from './campaignForm';

/** The form state that produces the contract body (the backend DiscoveryUiContractTests posts that body to the real API). */
export const contractForm: CampaignForm = {
  name: '  Nhà thầu xây dựng Hà Nội ', productLine: 'CONBASE', sourceCodes: ['GOOGLE_PLACES'], enrichWebsite: true,
  industries: 'Xây dựng\nCơ khí, xây dựng', provinces: 'Hà Nội; Bắc Ninh', keywords: 'công ty xây dựng, nhà thầu,',
  companySizeMin: '20', companySizeMax: '500', targetCount: '300', dailyLimit: '60', budget: '2000000', costPerRequest: '32.5',
  scheduleType: 'INTERVAL', scheduleCron: '0 8 * * *', scheduleIntervalMinutes: '720', requireReview: false, autoImportMinScore: '60', defaultOwnerUserId: null,
  regions: ['NORTH'], businessTypes: ['TNHH', 'CO_PHAN'], targetWebsites: 'https://www.kimthanh-xaydung.vn/gioi-thieu\nkimthanh-xaydung.vn',
  softwareNeeds: 'quản lý công trình; chấm công', aiResearch: true,
};

describe('campaign form contract', () => {
  it('builds exactly the body pinned by campaign-request.contract.json', () => {
    expect(buildCampaignBody(contractForm)).toEqual(contract.body);
    expect(validateCampaign(contractForm)).toEqual({});
  });

  it('uses the server field names (CampaignRequest) so server errors land on form fields', () => {
    expect(Object.keys(emptyCampaignForm()).sort()).toEqual([...contract.formFields].sort());
    const bodyKeys = Object.keys(buildCampaignBody(emptyCampaignForm())).filter((k) => k !== 'rowVersion').sort();
    expect(bodyKeys).toEqual([...contract.formFields].sort());
  });

  it('round-trips a CampaignDto through the form', () => {
    const dto = { ...contract.body, id: 5, code: 'DC-5', rowVersion: 'AAAAAAAAB9E=' } as unknown as CampaignDto;
    expect(buildCampaignBody(campaignToForm(dto), dto.rowVersion)).toEqual({ ...contract.body, rowVersion: 'AAAAAAAAB9E=' });
  });

  it('sends the cron only for CRON schedules and the interval only for INTERVAL schedules', () => {
    const cron = buildCampaignBody({ ...contractForm, scheduleType: 'CRON', scheduleCron: ' 0 8 * * 1-5 ' });
    expect(cron).toMatchObject({ scheduleType: 'CRON', scheduleCron: '0 8 * * 1-5', scheduleIntervalMinutes: null });
    expect(buildCampaignBody({ ...contractForm, scheduleType: 'MANUAL' })).toMatchObject({ scheduleCron: null, scheduleIntervalMinutes: null });
  });

  it('splits lists like the server (trim, de-duplicate case-insensitively)', () => {
    expect(splitList(' a, B ;\n b,,c ')).toEqual(['a', 'B', 'c']);
  });
});

describe('validateCampaign mirrors DiscoveryCampaignService', () => {
  const ok = contractForm;
  const key = (v: Partial<CampaignForm>) => Object.fromEntries(Object.entries(validateCampaign({ ...ok, ...v })).map(([k, e]) => [k, e![0]]));

  it('requires name, product line, a source and a keyword or industry', () => {
    expect(key({ name: ' ', productLine: '', sourceCodes: [], keywords: '', industries: '', targetWebsites: '' })).toEqual({
      name: 'required', productLine: 'required', sourceCodes: 'sourceRequired', keywords: 'keywordOrIndustry',
    });
    expect(key({ keywords: '' })).toEqual({});
    expect(key({ name: 'x'.repeat(201) })).toEqual({ name: 'maxLength' });
  });

  it('checks target, daily limit and auto-import score ranges as whole numbers', () => {
    expect(key({ targetCount: '0', dailyLimit: '10001', autoImportMinScore: '101' })).toEqual({ targetCount: 'intRange', dailyLimit: 'intRange', autoImportMinScore: 'intRange' });
    expect(key({ targetCount: '100000', dailyLimit: '1', autoImportMinScore: '0' })).toEqual({});
    expect(key({ targetCount: '2.5', dailyLimit: '' })).toEqual({ targetCount: 'intRange', dailyLimit: 'required' });
  });

  it('checks size order, negative money and list sizes', () => {
    expect(key({ companySizeMin: '600', companySizeMax: '500' })).toEqual({ companySizeMin: 'sizeOrder' });
    expect(key({ companySizeMin: '-1' })).toEqual({ companySizeMin: 'intRange' });
    expect(key({ budget: '-5', costPerRequest: 'abc' })).toEqual({ budget: 'nonNegative', costPerRequest: 'nonNegative' });
    expect(key({ provinces: Array.from({ length: 51 }, (_, i) => `P${i}`).join(',') })).toEqual({ provinces: 'listMax' });
    expect(key({ industries: 'x'.repeat(101) })).toEqual({ industries: 'entryMax' });
    const many = (n: number, p: string) => Array.from({ length: n }, (_, i) => `${p}${i}`).join(',');
    expect(key({ keywords: many(50, 'k'), provinces: many(50, 'p') })).toEqual({});
    expect(key({ keywords: many(50, 'k'), provinces: many(50, 'p'), industries: '' })).toEqual({});
    expect(key({ keywords: '', industries: many(50, 'i'), provinces: many(50, 'p') })).toEqual({});
  });

  it('validates schedules', () => {
    expect(key({ scheduleType: 'INTERVAL', scheduleIntervalMinutes: '14' })).toEqual({ scheduleIntervalMinutes: 'intervalMin' });
    expect(key({ scheduleType: 'CRON', scheduleCron: '' })).toEqual({ scheduleCron: 'required' });
    expect(key({ scheduleType: 'CRON', scheduleCron: '0 8 *' })).toEqual({ scheduleCron: 'cronFormat' });
    expect(key({ scheduleType: 'CRON', scheduleCron: '0 0 8 * * 1-5' })).toEqual({});
    expect(key({ scheduleType: 'MANUAL', scheduleIntervalMinutes: '1' })).toEqual({});
  });
});

describe('lead engine criteria (regions, business types, target websites, software needs)', () => {
  const key = (v: Partial<CampaignForm>) => Object.fromEntries(Object.entries(validateCampaign({ ...contractForm, ...v })).map(([k, e]) => [k, e![0]]));

  it('normalises target websites to company domains and rejects social networks', () => {
    expect(websiteDomain('https://www.Acme.vn/lien-he?x=1')).toBe('acme.vn');
    expect(websiteDomain('not a domain')).toBeNull();
    expect(key({ targetWebsites: 'https://www.facebook.com/acme' })).toEqual({ targetWebsites: 'websiteInvalid' });
    expect(key({ targetWebsites: 'acme' })).toEqual({ targetWebsites: 'websiteInvalid' });
  });

  it('allows a campaign of target websites only without search source or keywords', () => {
    expect(key({ keywords: '', industries: '', sourceCodes: [], targetWebsites: 'acme.vn' })).toEqual({});
    expect(key({ sourceCodes: [], targetWebsites: 'acme.vn' })).toEqual({ sourceCodes: 'sourceRequired' });
    expect(key({ keywords: '', industries: '', targetWebsites: '' })).toEqual({ keywords: 'keywordOrIndustry' });
  });

  it('counts the provinces of the selected regions in the combination limit when no province is listed', () => {
    const many = (n: number) => Array.from({ length: n }, (_, i) => `k${i}`).join(',');
    expect(key({ provinces: '', regions: ['NORTH', 'CENTRAL', 'SOUTH'], keywords: many(50) })).toEqual({});
    expect(key({ provinces: '', regions: ['NORTH', 'CENTRAL', 'SOUTH'], keywords: many(50), softwareNeeds: 'x'.repeat(101) })).toEqual({ softwareNeeds: 'entryMax' });
    const body = buildCampaignBody({ ...contractForm, regions: ['SOUTH'], businessTypes: [], aiResearch: false });
    expect(body).toMatchObject({ regions: ['SOUTH'], businessTypes: [], aiResearch: false });
  });
});

