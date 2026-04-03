# nosleep - 防止 CloudStudio 空间休眠工具

`nosleep` 用来包装长时间运行的命令，持续向 CloudStudio 空间的 `/healthz`
接口发送心跳，避免空间因空闲而自动休眠。

## 工作原理

1. 从 `/var/run/cloudstudio/space.yaml` 读取 `spacekey`、`region`、`host`
2. 生成健康检查地址：`https://{spacekey}--api.{region}.{host}/healthz`
3. 每隔 5 秒发送一次带 `Authorization: Bearer <token>` 的请求
4. 在后台维持心跳，同时在前台执行你原本的命令
5. 原命令结束后自动停止心跳，并保留原命令的退出码

## 准备步骤

### 1. 获取访问令牌

打开 [CloudStudio 访问令牌页面](https://cloudstudio.net/settings/tokens/new)，创建一个新令牌即可。

- 不需要额外勾选权限
- 创建后复制并妥善保存令牌
- 不要把令牌提交到代码仓库

### 2. 配置环境变量

```bash
export CS_HEALTHZ_TOKEN=你的访问令牌
```

建议把这行加入 `~/.bashrc` 或 `~/.zshrc`，避免每次重复设置。

### 3. 赋予脚本执行权限

```bash
chmod +x ./nosleep
```

## 使用方法

直接用 `./nosleep` 包住原始命令：

```bash
./nosleep python train.py
./nosleep sleep 1000
```

## 后台运行示例

适合关闭浏览器后继续执行的长任务：

```bash
nohup ./nosleep python train.py > task.log 2>&1 &
tail -f task.log
jobs -l
ps aux | grep python
```

## 常见场景

```bash
nohup ./nosleep python train.py --epochs 100 > training.log 2>&1 &
nohup ./nosleep python process_data.py > process.log 2>&1 &
nohup ./nosleep python server.py > server.log 2>&1 &
nohup ./nosleep make -j8 > build.log 2>&1 &
```

## 注意事项

1. `nosleep` 依赖 `curl`，请确认环境中已安装
2. 心跳失败会打印告警，但不会主动中断原命令
3. 如需终止后台任务，可使用 `kill PID` 或 `kill %job_id`
4. 注意 CloudStudio 空间本身的 CPU、内存和时长配额
5. `nosleep` 会返回原命令的退出码，便于继续在脚本里判断成功或失败

## 可选环境变量

除了 `CS_HEALTHZ_TOKEN` 外，还支持以下可选项：

```bash
CS_SPACE_CONFIG=/var/run/cloudstudio/space.yaml
CS_HEALTHZ_INTERVAL=5
CS_HEALTHZ_TIMEOUT=3
CS_HEALTHZ_URL=https://custom-healthz.example.com/healthz
```

- `CS_SPACE_CONFIG`：自定义 CloudStudio 配置文件路径
- `CS_HEALTHZ_INTERVAL`：心跳间隔，默认 5 秒
- `CS_HEALTHZ_TIMEOUT`：单次请求超时，默认 3 秒
- `CS_HEALTHZ_URL`：跳过自动拼接，直接指定心跳地址，适合调试
