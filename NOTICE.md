# NOTICE

本仓库包含以下第三方组件，其版权归原厂商所有：

- `build/payload/qcser.inf` —— 修改自 Quectel 官方驱动安装文件，用于补充本模块的
  USB 接口映射（VID_2CA3 / PID_4006，MI_00~MI_03）。
- `build/payload/qcusbser.sys`、`build/payload/qcusbser_x86.sys` —— Quectel 官方
  串口驱动（微软 WHQL 签名，未做任何修改）。
- `dist/DJI 4G 助手.exe` —— 上述驱动以资源形式内嵌在成品中。

这些文件仅用于让本工具在已持有该硬件的设备上直接可用，不构成对上述组件的再授权。
如果你是该模块或驱动的权利方并希望移除相关内容，请开 issue 联系。

本项目与 DJI（大疆）、Quectel（移远）无任何关联，为第三方非官方工具。
使用本工具造成的任何后果由使用者自行承担。

## 授权范围

`LICENSE` 中的 MIT 许可仅适用于本项目的原创代码与文档
（`build/App.cs`、`build/Net.cs`、`build/*.ps1`、`README.md` 等）。

上述第三方驱动组件**不在** MIT 许可范围内，版权归原厂商所有。

The MIT license in `LICENSE` applies only to the original source code and
documents of this project. The Quectel driver components listed above are NOT
covered by that license and remain the property of their respective owners.