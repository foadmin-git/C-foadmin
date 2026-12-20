# 主题系统使用指南

## 🎨 主题系统已集成

项目已完整集成多色主题系统，支持 8 套预设主题 + 自定义主题。

## 📍 如何使用

### 1. 切换主题
- 点击右上角的 🖌️ 画笔图标
- 选择预设主题或自定义颜色
- 主题会立即应用并保存到本地存储

### 2. 在组件中使用主题变量

#### 在 CSS 中使用：
```css
.my-button {
  background: var(--theme-primary);
  color: white;
}

.my-button:hover {
  background: var(--theme-primary-dark);
}

.my-link {
  color: var(--theme-primary);
}

.my-badge {
  background: rgba(var(--theme-primary-rgb), 0.1);
}
```

#### 在 Tailwind 中使用（需要内联样式）：
```vue
<template>
  <button :style="{ backgroundColor: 'var(--theme-primary)' }">
    主题按钮
  </button>
</template>
```

#### 在 JavaScript 中使用：
```javascript
const primaryColor = getComputedStyle(document.documentElement)
  .getPropertyValue('--theme-primary')
```

## 🎯 可用的 CSS 变量

| 变量名 | 说明 | 示例值 |
|--------|------|--------|
| `--theme-primary` | 主色调 | #0031ff |
| `--theme-primary-light` | 浅色变体 | #0093ff |
| `--theme-primary-dark` | 深色变体 | #0028d8 |
| `--theme-primary-rgb` | 主色 RGB 值 | 0, 49, 255 |
| `--theme-primary-light-rgb` | 浅色 RGB 值 | 0, 147, 255 |
| `--theme-primary-dark-rgb` | 深色 RGB 值 | 0, 40, 216 |

## 🎨 预设主题列表

1. **默认蓝** (`default-blue`) - 经典商务蓝
2. **优雅紫** (`elegant-purple`) - 神秘优雅紫
3. **清新绿** (`fresh-green`) - 自然清新绿
4. **热情红** (`passion-red`) - 活力热情红
5. **活力橙** (`vibrant-orange`) - 温暖活力橙
6. **科技青** (`tech-cyan`) - 科技清新青
7. **极客黑** (`geek-black`) - 极简极客黑
8. **玫瑰粉** (`rose-pink`) - 浪漫玫瑰粉

## 💡 示例：将按钮改为主题色

### 修改前：
```vue
<el-button type="primary">按钮</el-button>
```

### 修改后（自动跟随主题）：
```vue
<el-button 
  type="primary"
  :style="{
    backgroundColor: 'var(--theme-primary)',
    borderColor: 'var(--theme-primary)'
  }"
  @mouseenter="$event.target.style.backgroundColor = 'var(--theme-primary-dark)'"
  @mouseleave="$event.target.style.backgroundColor = 'var(--theme-primary)'"
>
  按钮
</el-button>
```

## 🔧 添加新主题

编辑 `src/utils/theme.js`，在 `presetThemes` 数组中添加：

```javascript
{
  id: 'my-theme',
  name: '我的主题',
  primary: '#ff0000',
  primaryLight: '#ff6666',
  primaryDark: '#cc0000',
  description: '自定义描述'
}
```

## 📝 注意事项

1. **登录页保持固定颜色**：登录页使用硬编码的品牌色，不跟随主题
2. **第三方组件**：Element Plus 组件的主题需要通过 CSS 覆盖
3. **暗黑模式**：主题色与暗黑模式完全兼容
4. **持久化**：主题选择会自动保存到 localStorage

## 🐛 调试技巧

在浏览器控制台查看当前主题：
```javascript
// 查看保存的主题配置
JSON.parse(localStorage.getItem('theme-config'))

// 查看当前 CSS 变量
getComputedStyle(document.documentElement).getPropertyValue('--theme-primary')
```

## ✨ 推荐更新清单

为了完整体验主题系统，建议逐步更新以下组件：

- [x] HeaderTabs（标签页激活色）
- [ ] Sidebar（菜单激活状态）
- [ ] 全局按钮样式
- [ ] 表单组件焦点色
- [ ] 卡片边框色
- [ ] 链接颜色

## 📞 反馈

如有问题或建议，请联系开发团队。
