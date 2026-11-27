package io.github.dovecoteescapee.byedpi.utility

import android.content.pm.PackageManager

object YouTubePackages {
    private val supported = listOf(
        "com.google.android.youtube.tv",
        "com.google.android.youtube",
    )

    fun installed(packageManager: PackageManager): List<String> = supported.filter { packageName ->
        try {
            packageManager.getPackageInfo(packageName, 0)
            true
        } catch (_: PackageManager.NameNotFoundException) {
            false
        }
    }

    fun preferred(packageManager: PackageManager): String? = installed(packageManager).firstOrNull()
}
