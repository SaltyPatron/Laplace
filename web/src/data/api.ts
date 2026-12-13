import { apiGet, apiGetArrayBuffer, apiPost, apiPostBody, type ApiOptions } from '../api/client';
import { contentReceipt, type ContentReceipt, type ContentMode, type ContentPayload, type ContentReadback } from './content';
export async function admitContent(mode: ContentMode, payload: ContentPayload, options: ApiOptions) {
  return contentReceipt(await apiPost<unknown>(`/v1/content/${mode}`, payload, options));
}
export async function readContent(id: string, options: ApiOptions) {
  const data = await apiGet<ContentReadback>(`/v1/content/${encodeURIComponent(id)}?compact=true`, options);
  if (data.file_id !== id.toLowerCase() || (data.receipt && contentReceipt(data.receipt).file_id !== data.file_id))
    throw new Error('The response identifies a different file.');
  return data;
}
export interface UserContentListItem {
  file_id: string;
  label: string;
  tier: number | null;
  receipt?: ContentReceipt;
  bytes: number;
}
export interface UserContentListResponse {
  source: string;
  items: UserContentListItem[];
}
export function listContent(limit = 50, options: ApiOptions = {}) {
  return apiGet<UserContentListResponse>(`/v1/content?limit=${limit}`, options);
}
export function readContentBytes(id: string, options: ApiOptions) {
  return apiGetArrayBuffer(`/v1/content/${encodeURIComponent(id)}/raw`, options);
}

export async function admitContentRaw(
  mode: ContentMode,
  meta: { name: string; path: string },
  body: BodyInit,
  options: ApiOptions,
) {
  const query = new URLSearchParams({ name: meta.name, path: meta.path });
  return contentReceipt(await apiPostBody<unknown>(
    `/v1/content/${mode}/raw?${query.toString()}`,
    body,
    'application/octet-stream',
    options,
  ));
}
