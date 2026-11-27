package io.github.dovecoteescapee.byedpi.activities

import android.annotation.SuppressLint
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.net.VpnService
import android.os.Build
import android.os.Bundle
import android.util.Log
import android.widget.Toast
import androidx.activity.result.contract.ActivityResultContracts
import androidx.appcompat.app.AppCompatActivity
import io.github.dovecoteescapee.byedpi.data.AppStatus
import io.github.dovecoteescapee.byedpi.data.FAILED_BROADCAST
import io.github.dovecoteescapee.byedpi.data.Mode
import io.github.dovecoteescapee.byedpi.data.SENDER
import io.github.dovecoteescapee.byedpi.data.STARTED_BROADCAST
import io.github.dovecoteescapee.byedpi.data.STOPPED_BROADCAST
import io.github.dovecoteescapee.byedpi.data.Sender
import io.github.dovecoteescapee.byedpi.databinding.ActivityMainBinding
import io.github.dovecoteescapee.byedpi.services.ServiceManager
import io.github.dovecoteescapee.byedpi.services.appStatus
import io.github.dovecoteescapee.byedpi.utility.YouTubePackages
import io.github.dovecoteescapee.byedpi.utility.getPreferences

class MainActivity : AppCompatActivity() {
    private lateinit var binding: ActivityMainBinding

    private val vpnRegister = registerForActivityResult(ActivityResultContracts.StartActivityForResult()) {
        if (it.resultCode == RESULT_OK) {
            ServiceManager.start(this, Mode.VPN)
        } else {
            Toast.makeText(this, "Для локального обхода нужно разрешение VPN", Toast.LENGTH_LONG).show()
            updateStatus()
        }
    }

    private val receiver = object : BroadcastReceiver() {
        override fun onReceive(context: Context?, intent: Intent?) {
            if (intent == null) return
            when (intent.action) {
                STARTED_BROADCAST -> {
                    updateStatus()
                    binding.root.postDelayed({ openYouTube() }, 700)
                }
                STOPPED_BROADCAST -> updateStatus()
                FAILED_BROADCAST -> {
                    val sender = intent.getIntExtra(SENDER, Sender.VPN.ordinal)
                    Log.e(TAG, "Service failed: $sender")
                    Toast.makeText(this@MainActivity, "Не удалось запустить обход. Проверьте стратегию в настройках.", Toast.LENGTH_LONG).show()
                    updateStatus()
                }
            }
        }
    }

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)
        configureDefaults()
        binding = ActivityMainBinding.inflate(layoutInflater)
        setContentView(binding.root)

        val intentFilter = IntentFilter().apply {
            addAction(STARTED_BROADCAST)
            addAction(STOPPED_BROADCAST)
            addAction(FAILED_BROADCAST)
        }
        @SuppressLint("UnspecifiedRegisterReceiverFlag")
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            registerReceiver(receiver, intentFilter, RECEIVER_EXPORTED)
        } else {
            registerReceiver(receiver, intentFilter)
        }

        binding.statusButton.setOnClickListener {
            if (appStatus.first == AppStatus.Halted) startConnection() else ServiceManager.stop(this)
        }
        binding.openYoutubeButton.setOnClickListener { openYouTube() }
        binding.settingsButton.setOnClickListener {
            if (appStatus.first == AppStatus.Halted) {
                startActivity(Intent(this, SettingsActivity::class.java))
            } else {
                Toast.makeText(this, "Остановите обход перед изменением стратегии", Toast.LENGTH_SHORT).show()
            }
        }
        binding.statusButton.requestFocus()
        updateStatus()

        binding.root.postDelayed({
            if (appStatus.first == AppStatus.Running) openYouTube() else startConnection()
        }, 600)
    }

    override fun onResume() {
        super.onResume()
        updateStatus()
    }

    override fun onDestroy() {
        super.onDestroy()
        unregisterReceiver(receiver)
    }

    private fun configureDefaults() {
        val preferences = getPreferences()
        if (preferences.getBoolean("lumen_initialized", false)) return
        preferences.edit()
            .putBoolean("lumen_initialized", true)
            .putString("byedpi_mode", "vpn")
            .putBoolean("byedpi_enable_cmd_settings", true)
            .putString("byedpi_cmd_args", "--disorder 1 --auto=torst --tlsrec 1+s --udp-fake 6")
            .putString("dns_ip", "1.1.1.1")
            .putBoolean("ipv6_enable", false)
            .apply()
    }

    private fun startConnection() {
        if (YouTubePackages.preferred(packageManager) == null) {
            Toast.makeText(this, "YouTube не найден на этом устройстве", Toast.LENGTH_LONG).show()
            return
        }
        val prepareIntent = VpnService.prepare(this)
        if (prepareIntent != null) vpnRegister.launch(prepareIntent) else ServiceManager.start(this, Mode.VPN)
    }

    private fun openYouTube() {
        val packageName = YouTubePackages.preferred(packageManager) ?: run {
            Toast.makeText(this, "YouTube не найден на этом устройстве", Toast.LENGTH_LONG).show()
            return
        }
        val launchIntent = packageManager.getLeanbackLaunchIntentForPackage(packageName)
            ?: packageManager.getLaunchIntentForPackage(packageName)
        if (launchIntent != null) {
            startActivity(launchIntent)
        } else {
            Toast.makeText(this, "Не удалось открыть YouTube", Toast.LENGTH_LONG).show()
        }
    }

    private fun updateStatus() {
        val running = appStatus.first == AppStatus.Running
        binding.statusText.text = if (running) "Обход активен · YouTube готов" else "Готово к запуску"
        binding.statusButton.text = if (running) "Остановить обход" else "Запустить и открыть YouTube"
        val packageName = YouTubePackages.preferred(packageManager)
        binding.proxyAddress.text = when {
            packageName != null && running -> "Только $packageName · остальные приложения напрямую"
            packageName != null -> "Локальный обход · только YouTube · без внешнего сервера"
            else -> "YouTube не найден на этом устройстве"
        }
        binding.statusButton.isEnabled = true
    }

    companion object {
        private val TAG: String = MainActivity::class.java.simpleName
    }
}
