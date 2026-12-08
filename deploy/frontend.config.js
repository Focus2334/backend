/*
 * Production-конфигурация демо-фронтенда за Caddy.
 *
 * Caddy раздаёт панель и проксирует API на одном origin (тот же хост/схема,
 * что и у самой страницы), поэтому Identity и Manager указывают на location.origin.
 * CORS при этом не требуется.
 *
 * Файл копируется remote-deploy.ps1 в $RemoteDir/frontend/config.js поверх
 * пустого frontend/config.js из репозитория.
 */
window.CMV_CONFIG = {
    identity: location.origin,
    manager: location.origin
};
