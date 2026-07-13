# ───────────────────────────────────────────────────────────────────────
#  Soul Pilates — Frontend (Astro static) Dockerfile
#  Build context: ./SoulPilates.Astro
#  Build: docker build -t soulpilates/frontend:latest -f SoulPilates.Astro/Dockerfile SoulPilates.Astro
# ───────────────────────────────────────────────────────────────────────

# Stage 1 — build static bundle
FROM node:22-alpine AS build
WORKDIR /src

COPY package.json package-lock.json* ./
RUN npm ci || npm install

COPY . .

# PUBLIC_API_URL is baked into the static bundle at build time. Override with:
#   docker build --build-arg PUBLIC_API_URL=https://api.soulpilates.com ...
ARG PUBLIC_API_URL=http://localhost:5000
ENV PUBLIC_API_URL=$PUBLIC_API_URL
RUN npm run build

# Stage 2 — runtime via nginx
FROM nginx:1.27-alpine AS runtime

# Custom config: proper SPA-ish fallbacks for Astro's directory-style URLs
COPY nginx.conf /etc/nginx/conf.d/default.conf

COPY --from=build /src/dist /usr/share/nginx/html

EXPOSE 80
CMD ["nginx", "-g", "daemon off;"]
