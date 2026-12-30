plugins {
    id("com.android.application")
    id("org.jetbrains.kotlin.android")
}

// Release signing comes from environment variables (set as GitHub Actions secrets).
// Without them the release APK is signed with the debug key, which is fine for testing
// but means a later properly-signed build cannot update it in place.
val keystorePath: String? = System.getenv("MDM_KEYSTORE_PATH")

android {
    namespace = "com.webapp.mdmagent"
    compileSdk = 35

    defaultConfig {
        applicationId = "com.webapp.mdmagent"
        minSdk = 26
        targetSdk = 35
        versionCode = (System.getenv("MDM_VERSION_CODE") ?: "1").toInt()
        versionName = System.getenv("MDM_VERSION_NAME") ?: "1.0.0"
        // The agent talks to its server over HTTPS only. Debug builds may use a local http:// test server.
        manifestPlaceholders["cleartext"] = "false"
    }

    signingConfigs {
        if (keystorePath != null) {
            create("release") {
                storeFile = file(keystorePath)
                storePassword = System.getenv("MDM_KEYSTORE_PASSWORD")
                keyAlias = System.getenv("MDM_KEY_ALIAS")
                keyPassword = System.getenv("MDM_KEY_PASSWORD")
                // Enable all signature schemes so device-owner provisioning works regardless of
                // which checksum method Android uses (v1 JAR + v2/v3 block).
                enableV1Signing = true
                enableV2Signing = true
                enableV3Signing = true
            }
        }
    }

    buildTypes {
        debug { manifestPlaceholders["cleartext"] = "true" }
        release {
            isMinifyEnabled = false
            signingConfig = if (keystorePath != null) signingConfigs.getByName("release") else signingConfigs.getByName("debug")
        }
    }

    compileOptions {
        sourceCompatibility = JavaVersion.VERSION_17
        targetCompatibility = JavaVersion.VERSION_17
    }
    kotlinOptions {
        jvmTarget = "17"
    }
    buildFeatures {
        buildConfig = true
    }
}

dependencies {
    implementation("androidx.core:core-ktx:1.13.1")
    implementation("androidx.work:work-runtime-ktx:2.9.1")
    implementation("org.jetbrains.kotlinx:kotlinx-coroutines-android:1.8.1")
    // Push wake-ups. Configured at runtime from the server (no google-services.json baked into the APK).
    implementation("com.google.firebase:firebase-messaging:24.1.0")
}
