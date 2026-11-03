# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

---

## [3.3.3-dev.2] - 2026-11-04

### ✨ 新增

- 新增「探测并发数」配置项，可在插件配置页填写，默认 1，范围 1–16。
- 增量探测、全量探测、入库自动探测与补探测统一使用同一份并发配置，运行中可分别受其约束。

### ♻️ 变更

- 批量探测按并发数并行处理，入库自动探测不再使用固定的并发上限。

---

## [3.3.3-dev.1] - 2026-11-04

### ⚡ 性能

- 批量探测启动时不再在持锁状态下扫描整个媒体库，`启动/停止` 接口不再被大库卡住；扫描改在探测任务内进行。
- 入库自动探测增加并发上限与队列上限，避免整库扫描时把 CPU/网络/数据库打满。
- 库概览（总数/已探测/未探测）增加 30 秒缓存，并支持 `?refresh=true` 强制刷新；打开配置页不再每次都全库扫描。
- 全量探测改为按时间节流写进度日志（首项、每 10 秒、末项），避免十万级媒体库写入十万条日志。
- 播放尝试表的清理改为最多每分钟一次，避免每次进度上报都全表扫描。

### 🛡️ 安全

- 日志与配置页中的文件名统一做截断（120/200 字符）并过滤控制字符，防止构造文件名伪造日志行或放大日志写入。
- `POST /FastStrm/Probe/Start` 校验 `mode` 参数，非法值返回 400，不再静默退化为全库探测。
- 关闭服务时取消并释放残留的单条探测取消源，修复取消源泄漏与随之而来的 `ObjectDisposedException` 竞态。

---
