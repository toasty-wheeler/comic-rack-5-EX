plugins {
    id("org.jetbrains.kotlin.jvm")
}

java {
    sourceCompatibility = JavaVersion.VERSION_17
    targetCompatibility = JavaVersion.VERSION_17
}

kotlin {
    compilerOptions {
        jvmTarget.set(org.jetbrains.kotlin.gradle.dsl.JvmTarget.JVM_17)
    }
}

dependencies {
    testImplementation(kotlin("test"))
    testImplementation("org.junit.jupiter:junit-jupiter:5.11.4")
    testRuntimeOnly("org.junit.platform:junit-platform-launcher")
}

tasks.test {
    useJUnitPlatform()
}

tasks.register<JavaExec>("runTestServer") {
    description = "Runs the sync server on a folder, for testing against a real ComicRack"
    classpath = sourceSets["test"].runtimeClasspath
    mainClass.set("org.comicrack.sync.TestServerKt")
    args(project.findProperty("folder")?.toString() ?: layout.buildDirectory.dir("sync-test").get().asFile.path)
}

tasks.register<JavaExec>("runEditBooks") {
    classpath = sourceSets["test"].runtimeClasspath
    mainClass.set("org.comicrack.sync.EditBooks")
    args(project.findProperty("folder")?.toString() ?: "sync-test")
}
