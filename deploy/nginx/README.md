# Host Nginx

| Repository file | VPS destination | Frontend | API and hubs | RustFS |
|---|---|---:|---:|---:|
| production.conf | /etc/nginx/conf.d/00-soulpilates-com.conf | 3719 | 8391 | 6324 |
| staging.conf | /etc/nginx/conf.d/00-staging.conf | 3819 | 8491 | 6424 |

The [production snapshot](reference/00-soulpilates-com.conf.txt) records the VPS configuration supplied on 2026-12-30 for comparison only. Install `production.conf` for the live domain. The separate `SoulPilates.Astro/nginx.conf` serves static files inside the frontend container.

The proposed production changes apply the Stripe-specific 1 MB limit to `/api/payment/webhook` and repeat server headers on the media location because it defines its own Cache-Control header. Check the provider URLs before rollout.

## Validate locally

Run `deploy/nginx/test.sh` from the repository root with Bash, OpenSSL and Docker. It tests both files together using temporary certificates without publishing ports. This checks syntax only.

## Install one domain at a time

1. Inspect `sudo nginx -T` on the VPS for duplicate names and existing includes. Back up the existing destination **outside** conf.d. Compare it with the proposed file using `sudo diff -u /etc/nginx/conf.d/00-soulpilates-com.conf deploy/nginx/production.conf`. Preserve any newer host-specific changes.
2. Confirm DNS and certificate paths with `sudo certbot certificates`. Production needs both the apex and www on the same certificate. For a new host, first install only the port 80 block, create /var/www/certbot and enable it after a successful syntax test. Obtain the certificate using `sudo certbot certonly --webroot -w /var/www/certbot -d staging.soulpilates.com.vn` or replace the domain argument with `-d soulpilates.com.vn -d www.soulpilates.com.vn` for production.
3. Staging HTTPS defaults to loopback access. Add approved VPN or team addresses before `deny all` in the staged copy. External webhook deliveries are blocked too. Use a dedicated test arrangement before testing provider callbacks.
4. Install only the selected file, for example `sudo install -m 0644 deploy/nginx/staging.conf /etc/nginx/conf.d/00-staging.conf`. Run `sudo nginx -t && sudo systemctl reload nginx`. If validation fails, restore the previous file before any future reload.
5. Verify the site, anonymous API status (401), an existing image and the www redirect on production. To test locally on the VPS, run `curl --resolve staging.soulpilates.com.vn:443:127.0.0.1 -i https://staging.soulpilates.com.vn/api/settings`. Check automatic certificate renewal and reload after renewal.

To roll back, restore the backed-up file or move a newly introduced vhost outside conf.d, then validate and reload again. App releases never install or reload Nginx.
