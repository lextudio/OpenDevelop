// What the start says, in the first of the browser's languages that is here. index.html has the texts for the case that no script arrives.

const english = {
	again: 'Try again',
	steps: {
		page: 'Loading…',
		checks: 'Checking the browser…',
		ide: 'Downloading OpenDevelop…',
		files: 'Reading your files…',
		runtime: 'Downloading .NET…',
		start: 'Starting OpenDevelop…',
	},
	seconds: n => `${n} s`,
	notDownloaded: 'OpenDevelop could not be downloaded. Check the connection and try again.',
	notStarted: 'OpenDevelop could not start. Your files are kept.',
	stalled: 'Nothing has moved for a while. You can wait, or try again; your files are kept.',
	screen: 'OpenDevelop needs a larger screen. Use a current Chrome or Edge on a computer.',
	address: 'OpenDevelop runs only at an address that starts with https://.',
	webGpu: 'This browser has no WebGPU, with which OpenDevelop draws. Use a current Chrome or Edge on a computer.',
	waiting: 'This browser cannot run OpenDevelop, because WebAssembly cannot wait in it (JSPI). Use a current Chrome or Edge on a computer.',
	memory: 'OpenDevelop was opened without the shared memory that it needs. Open it in a tab of its own, not inside another page.',
	adapter: 'The browser gives OpenDevelop no graphics adapter. Turn on graphics acceleration in the browser\'s settings and restart the browser, or update the graphics driver.',
	drawing: 'This browser does not show what OpenDevelop draws. Turn on graphics acceleration in the browser\'s settings and restart the browser, or update the graphics driver. If you start anyway, the page may stay empty.',
	anyway: 'Start anyway',
	desktop: { about: 'OpenDevelop is a free IDE for C# and .NET. It also runs on Windows, macOS and Linux.', install: 'Install it on a computer', compare: 'Compare the versions' },
	signIn: {
		question: name => `Git needs you to sign in at GitHub for ${name}.`, start: 'Sign in', cancel: 'Cancel',
		waiting: 'Sign in at GitHub in the other window.', again: 'Open it again', blocked: 'Sign in at GitHub.',
	},
	clone: {
		title: name => `Cloning ${name}`, connecting: 'Connecting to GitHub…', cancel: 'Cancel', close: 'Close',
		receive: 'receiving objects', resolve: 'resolving deltas', files: 'writing files', failed: name => `${name} was not cloned`,
	},
	deviceLost: 'The browser does not keep the graphics device with which OpenDevelop draws. Restart the browser or update the graphics driver, and try again. What was open is open again then, also text that was not saved.',
};

const simplified = {
	again: '重试',
	steps: {
		page: '正在加载…',
		checks: '正在检查浏览器…',
		ide: '正在下载 OpenDevelop…',
		files: '正在读取你的文件…',
		runtime: '正在下载 .NET…',
		start: '正在启动 OpenDevelop…',
	},
	seconds: n => `${n} 秒`,
	notDownloaded: '无法下载 OpenDevelop。请检查网络连接，然后重试。',
	notStarted: 'OpenDevelop 无法启动。你的文件都还在。',
	stalled: '已经有一段时间没有进展。你可以继续等待，也可以重试；你的文件都还在。',
	screen: 'OpenDevelop 需要更大的屏幕。请在电脑上使用新版 Chrome 或 Edge。',
	address: 'OpenDevelop 只能在以 https:// 开头的地址上运行。',
	webGpu: '此浏览器不支持 OpenDevelop 绘图所用的 WebGPU。请在电脑上使用新版 Chrome 或 Edge。',
	waiting: '此浏览器无法运行 OpenDevelop，因为它的 WebAssembly 不支持等待（JSPI）。请在电脑上使用新版 Chrome 或 Edge。',
	memory: 'OpenDevelop 打开时没有获得所需的共享内存。请在单独的标签页中打开，不要嵌入其他网页。',
	adapter: '浏览器没有为 OpenDevelop 提供图形适配器。请在浏览器设置中开启图形加速并重启浏览器，或者更新显卡驱动程序。',
	drawing: '此浏览器无法显示 OpenDevelop 绘制的内容。请在浏览器设置中开启图形加速并重启浏览器，或者更新显卡驱动程序。如果仍要启动，页面可能一直是空白的。',
	anyway: '仍要启动',
	desktop: { about: 'OpenDevelop 是免费的 C# 和 .NET IDE，也有 Windows、macOS 和 Linux 桌面版。', install: '在电脑上安装', compare: '比较各版本' },
	signIn: {
		question: name => `对 ${name} 使用 Git 需要登录 GitHub。`, start: '登录', cancel: '取消',
		waiting: '请在另一个窗口中登录 GitHub。', again: '重新打开', blocked: '登录 GitHub。',
	},
	clone: {
		title: name => `正在克隆 ${name}`, connecting: '正在连接 GitHub…', cancel: '取消', close: '关闭',
		receive: '正在接收对象', resolve: '正在处理增量', files: '正在写入文件', failed: name => `未能克隆 ${name}`,
	},
	deviceLost: '浏览器无法保持 OpenDevelop 绘图所用的图形设备。请重启浏览器或更新显卡驱动程序，然后重试。之前打开的内容会重新打开，包括未保存的文字。',
};

const traditional = {
	again: '重試',
	steps: {
		page: '正在載入…',
		checks: '正在檢查瀏覽器…',
		ide: '正在下載 OpenDevelop…',
		files: '正在讀取你的檔案…',
		runtime: '正在下載 .NET…',
		start: '正在啟動 OpenDevelop…',
	},
	seconds: n => `${n} 秒`,
	notDownloaded: '無法下載 OpenDevelop。請檢查網路連線，然後重試。',
	notStarted: 'OpenDevelop 無法啟動。你的檔案都還在。',
	stalled: '已經有一段時間沒有進展。你可以繼續等待，也可以重試；你的檔案都還在。',
	screen: 'OpenDevelop 需要較大的螢幕。請在電腦上使用新版 Chrome 或 Edge。',
	address: 'OpenDevelop 只能在以 https:// 開頭的位址上執行。',
	webGpu: '此瀏覽器不支援 OpenDevelop 繪圖所用的 WebGPU。請在電腦上使用新版 Chrome 或 Edge。',
	waiting: '此瀏覽器無法執行 OpenDevelop，因為它的 WebAssembly 不支援等待（JSPI）。請在電腦上使用新版 Chrome 或 Edge。',
	memory: 'OpenDevelop 開啟時沒有取得所需的共用記憶體。請在單獨的分頁中開啟，不要嵌入其他網頁。',
	adapter: '瀏覽器沒有為 OpenDevelop 提供圖形介面卡。請在瀏覽器設定中開啟圖形加速並重新啟動瀏覽器，或者更新顯示卡驅動程式。',
	drawing: '此瀏覽器無法顯示 OpenDevelop 繪製的內容。請在瀏覽器設定中開啟圖形加速並重新啟動瀏覽器，或者更新顯示卡驅動程式。如果仍要啟動，頁面可能一直是空白的。',
	anyway: '仍要啟動',
	desktop: { about: 'OpenDevelop 是免費的 C# 和 .NET IDE，也有 Windows、macOS 和 Linux 桌面版。', install: '在電腦上安裝', compare: '比較各版本' },
	signIn: {
		question: name => `對 ${name} 使用 Git 需要登入 GitHub。`, start: '登入', cancel: '取消',
		waiting: '請在另一個視窗中登入 GitHub。', again: '重新開啟', blocked: '登入 GitHub。',
	},
	clone: {
		title: name => `正在複製 ${name}`, connecting: '正在連線到 GitHub…', cancel: '取消', close: '關閉',
		receive: '正在接收物件', resolve: '正在處理差異', files: '正在寫入檔案', failed: name => `無法複製 ${name}`,
	},
	deviceLost: '瀏覽器無法保持 OpenDevelop 繪圖所用的圖形裝置。請重新啟動瀏覽器或更新顯示卡驅動程式，然後重試。之前開啟的內容會重新開啟，包括未儲存的文字。',
};

function choose() {
	for (const language of navigator.languages ?? [navigator.language]) {
		if (/^zh\b/i.test(language))
			return /\b(hant|tw|hk|mo)\b/i.test(language) ? ['zh-Hant', traditional] : ['zh-Hans', simplified];
		if (/^en\b/i.test(language))
			break;
	}
	return ['en', english];
}

export const [language, texts] = choose();
/** The website in the same language. */
export const documentation = 'https://opendevelop.net/' + (language === 'en' ? '' : language.toLowerCase() + '/');
