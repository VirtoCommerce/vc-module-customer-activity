angular.module('VirtoCommerce.CustomerActivity')
    .factory('VirtoCommerce.CustomerActivity.webApi', ['$resource', function ($resource) {
        return $resource('api/customer-activity');
    }]);
