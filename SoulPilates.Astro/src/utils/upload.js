// Soul Pilates — admin upload helper. Wraps multipart POST + DELETE for media endpoints.

const API = import.meta.env.PUBLIC_API_URL;

function getToken() {
  return localStorage.getItem('token');
}

/**
 * Upload an image to a media endpoint.
 * @param {string} relativeUrl  e.g. "/api/media/class-image/{id}"
 * @param {File}   file
 * @returns {Promise<{url:string,key:string}>}
 */
export async function uploadImage(relativeUrl, file) {
  const fd = new FormData();
  fd.append('file', file, file.name);

  const res = await fetch(`${API}${relativeUrl}`, {
    method: 'POST',
    headers: { 'Authorization': 'Bearer ' + getToken() },
    body: fd,
  });

  let payload = null;
  try { payload = await res.json(); } catch { /* ignore */ }

  if (!res.ok) {
    const msg = (payload && payload.error) || `Upload failed (HTTP ${res.status})`;
    throw new Error(msg);
  }
  return payload;
}

/**
 * Remove the image at a media endpoint.
 */
export async function deleteImage(relativeUrl) {
  const res = await fetch(`${API}${relativeUrl}`, {
    method: 'DELETE',
    headers: { 'Authorization': 'Bearer ' + getToken() },
  });
  if (!res.ok && res.status !== 204) {
    let msg = `Delete failed (HTTP ${res.status})`;
    try { const p = await res.json(); if (p && p.error) msg = p.error; } catch { /* ignore */ }
    throw new Error(msg);
  }
}
