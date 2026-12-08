/*
 * Необязательная конфигурация окружения фронтенда.
 *
 * Значения из window.CMV_CONFIG имеют приоритет ниже query-параметров и
 * localStorage, но выше встроенных значений по умолчанию (localhost:5001/5000).
 *
 * В репозитории файл пуст: значения по умолчанию подходят для локального запуска
 * (через MediaManagerService, статический сервер или прямое открытие файла).
 * При деплое за reverse-proxy (Caddy) remote-deploy.ps1 подменяет этот файл на
 * deploy/frontend.config.js, где Identity и Manager доступны по одному origin.
 */
window.CMV_CONFIG = window.CMV_CONFIG || {};
