Pod::Spec.new do |s|
  s.name           = 'PlanetimeSearch'
  s.version        = '1.0.0'
  s.summary        = 'Opens a SwiftUI search field ready to type in'
  s.author         = 'Planetime'
  s.homepage       = 'https://docs.expo.dev/modules/'
  s.platforms      = { :ios => '16.4' }
  s.source         = { git: '' }
  s.static_framework = true
  s.dependency 'ExpoModulesCore'
  s.dependency 'ExpoUI'
  s.pod_target_xcconfig = { 'DEFINES_MODULE' => 'YES' }
  s.source_files = '**/*.swift'
end
