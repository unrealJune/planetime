Pod::Spec.new do |s|
  s.name           = 'PlanetimePlanes'
  s.version        = '1.0.0'
  s.summary        = 'Draws the aircraft as one layer of the map'
  s.author         = 'Planetime'
  s.homepage       = 'https://docs.expo.dev/modules/'
  s.platforms      = { :ios => '16.4' }
  s.source         = { git: '' }
  s.static_framework = true
  s.dependency 'ExpoModulesCore'
  s.frameworks = 'Metal', 'MetalKit'
  s.pod_target_xcconfig = { 'DEFINES_MODULE' => 'YES', 'CLANG_CXX_LANGUAGE_STANDARD' => 'c++20' }
  s.source_files = '**/*.{swift,h,hpp,mm}'
  s.public_header_files = 'PlaneSky.h'
  s.private_header_files = 'shared/*'
end
