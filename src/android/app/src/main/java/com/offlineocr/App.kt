package com.offlineocr

import android.app.Application
import com.offlineocr.core.AppPaths

class App : Application() {
    override fun onCreate() {
        super.onCreate()
        instance = this
        AppPaths.init(this)
    }

    companion object {
        lateinit var instance: App
            private set
    }
}
